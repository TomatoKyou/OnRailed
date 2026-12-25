using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OnRailed.Installer
{
    internal static class GameConfigPatcher
    {
        public const string BootstrapAssemblyValue = "OnRailed.Bootstrap, Version=0.1.0.0, Culture=neutral, PublicKeyToken=null";
        public const string BootstrapTypeValue = "OnRailed.Bootstrap.OnRailedAppDomainManager";
        public const string ProbingPathEntry = @"onrailed\core";
        private static readonly XNamespace AssemblyBindingNs = "urn:schemas-microsoft-com:asm.v1";

        private static readonly string DefaultVanillaConfigXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<configuration>\r\n" +
            "  <startup>\r\n" +
            "    <supportedRuntime version=\"v4.0\" sku=\".NETFramework,Version=v4.5.2\" />\r\n" +
            "  </startup>\r\n" +
            "</configuration>\r\n";

        public static bool ContainsOnRailedHook(string xmlContent)
        {
            if (string.IsNullOrEmpty(xmlContent)) return false;
            return xmlContent.IndexOf("OnRailed.Bootstrap", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void BackupVanillaIfNeeded(string configPath, string backupPath)
        {
            if (File.Exists(backupPath)) return;
            string dir = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (File.Exists(configPath))
            {
                string current = File.ReadAllText(configPath, Encoding.UTF8);
                if (!ContainsOnRailedHook(current))
                {
                    File.Copy(configPath, backupPath, overwrite: false);
                    return;
                }
            }

            // If config was already patched before installer first ran, synthesize a clean vanilla backup
            File.WriteAllText(backupPath, DefaultVanillaConfigXml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public static void PatchFile(string configPath)
        {
            XDocument doc;
            if (File.Exists(configPath))
            {
                doc = XDocument.Load(configPath, LoadOptions.None);
            }
            else
            {
                doc = XDocument.Parse(DefaultVanillaConfigXml);
            }

            PatchDocument(doc);
            SaveXmlAtomically(doc, configPath);
        }

        public static void PatchDocument(XDocument doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            XElement root = doc.Root;
            if (root == null || root.Name != "configuration")
            {
                root = new XElement("configuration");
                doc.RemoveNodes();
                doc.Add(root);
            }

            XElement startup = root.Element("startup");
            if (startup == null)
            {
                startup = new XElement("startup",
                    new XElement("supportedRuntime",
                        new XAttribute("version", "v4.0"),
                        new XAttribute("sku", ".NETFramework,Version=v4.5.2")));
                root.AddFirst(startup);
            }

            XElement runtime = root.Element("runtime");
            if (runtime == null)
            {
                runtime = new XElement("runtime");
                root.Add(runtime);
            }

            SetOrCreateElementAttribute(runtime, "loadFromRemoteSources", "enabled", "true");
            SetOrCreateElementAttribute(runtime, "appDomainManagerAssembly", "value", BootstrapAssemblyValue);
            SetOrCreateElementAttribute(runtime, "appDomainManagerType", "value", BootstrapTypeValue);

            XElement binding = runtime.Element(AssemblyBindingNs + "assemblyBinding");
            if (binding == null)
            {
                binding = new XElement(AssemblyBindingNs + "assemblyBinding");
                runtime.Add(binding);
            }

            XElement probing = binding.Element(AssemblyBindingNs + "probing");
            if (probing == null)
            {
                probing = new XElement(AssemblyBindingNs + "probing", new XAttribute("privatePath", ProbingPathEntry));
                binding.Add(probing);
            }
            else
            {
                string existing = probing.Attribute("privatePath")?.Value ?? string.Empty;
                List<string> parts = SplitProbingPaths(existing);
                if (!parts.Any(p => string.Equals(p, ProbingPathEntry, StringComparison.OrdinalIgnoreCase)))
                {
                    parts.Add(ProbingPathEntry);
                }
                probing.SetAttributeValue("privatePath", string.Join(";", parts));
            }
        }

        public static void RestoreOrUnpatchFile(string configPath, string backupPath)
        {
            if (File.Exists(backupPath))
            {
                string backupText = File.ReadAllText(backupPath, Encoding.UTF8);
                if (!ContainsOnRailedHook(backupText))
                {
                    string tmp = configPath + ".onrailed.tmp";
                    File.Copy(backupPath, tmp, overwrite: true);
                    if (File.Exists(configPath)) File.Delete(configPath);
                    File.Move(tmp, configPath);
                    return;
                }
            }

            if (!File.Exists(configPath)) return;

            XDocument doc = XDocument.Load(configPath, LoadOptions.None);
            UnpatchDocument(doc);
            SaveXmlAtomically(doc, configPath);
        }

        public static void UnpatchDocument(XDocument doc)
        {
            XElement runtime = doc?.Root?.Element("runtime");
            if (runtime == null) return;

            runtime.Elements("appDomainManagerAssembly")
                .Where(e => ContainsOnRailedHook(e.Attribute("value")?.Value))
                .Remove();
            runtime.Elements("appDomainManagerType")
                .Where(e => ContainsOnRailedHook(e.Attribute("value")?.Value))
                .Remove();
            runtime.Elements("loadFromRemoteSources").Remove();

            XElement binding = runtime.Element(AssemblyBindingNs + "assemblyBinding");
            if (binding != null)
            {
                XElement probing = binding.Element(AssemblyBindingNs + "probing");
                if (probing != null)
                {
                    List<string> kept = SplitProbingPaths(probing.Attribute("privatePath")?.Value)
                        .Where(p => !string.Equals(p, ProbingPathEntry, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (kept.Count == 0) probing.Remove();
                    else probing.SetAttributeValue("privatePath", string.Join(";", kept));
                }
                if (!binding.HasElements) binding.Remove();
            }

            if (!runtime.HasElements) runtime.Remove();
        }

        public static bool VerifyPatched(string configPath, out List<string> issues)
        {
            issues = new List<string>();
            if (!File.Exists(configPath))
            {
                issues.Add("Missing UnrailedGame.exe.config");
                return false;
            }

            try
            {
                XDocument doc = XDocument.Load(configPath, LoadOptions.None);
                XElement runtime = doc.Root?.Element("runtime");
                if (runtime == null)
                {
                    issues.Add("Missing <runtime> section in UnrailedGame.exe.config");
                    return false;
                }

                string remoteVal = runtime.Element("loadFromRemoteSources")?.Attribute("enabled")?.Value;
                if (!string.Equals(remoteVal, "true", StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add("Missing <loadFromRemoteSources enabled=\"true\" />");
                }

                string asmVal = runtime.Element("appDomainManagerAssembly")?.Attribute("value")?.Value;
                if (!string.Equals(asmVal, BootstrapAssemblyValue, StringComparison.Ordinal))
                {
                    issues.Add("appDomainManagerAssembly mismatch (found: '" + (asmVal ?? "<missing>") + "')");
                }

                string typeVal = runtime.Element("appDomainManagerType")?.Attribute("value")?.Value;
                if (!string.Equals(typeVal, BootstrapTypeValue, StringComparison.Ordinal))
                {
                    issues.Add("appDomainManagerType mismatch (found: '" + (typeVal ?? "<missing>") + "')");
                }

                string probingVal = runtime.Element(AssemblyBindingNs + "assemblyBinding")
                    ?.Element(AssemblyBindingNs + "probing")
                    ?.Attribute("privatePath")?.Value;
                List<string> parts = SplitProbingPaths(probingVal);
                if (!parts.Any(p => string.Equals(p, ProbingPathEntry, StringComparison.OrdinalIgnoreCase)))
                {
                    issues.Add("Missing probing privatePath 'onrailed\\core'");
                }
            }
            catch (Exception ex)
            {
                issues.Add("Failed parsing UnrailedGame.exe.config: " + ex.Message);
            }

            return issues.Count == 0;
        }

        private static void SetOrCreateElementAttribute(XElement parent, string elemName, string attrName, string value)
        {
            XElement elem = parent.Element(elemName);
            if (elem == null)
            {
                elem = new XElement(elemName, new XAttribute(attrName, value));
                parent.Add(elem);
            }
            else
            {
                elem.SetAttributeValue(attrName, value);
            }
        }

        private static List<string> SplitProbingPaths(string raw)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return result;
            foreach (string part in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) result.Add(trimmed);
            }
            return result;
        }

        private static void SaveXmlAtomically(XDocument doc, string targetPath)
        {
            string tmp = targetPath + ".onrailed.tmp";
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true,
                IndentChars = "  ",
                NewLineChars = "\r\n",
                OmitXmlDeclaration = false
            };

            using (var writer = XmlWriter.Create(tmp, settings))
            {
                doc.Save(writer);
            }

            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(tmp, targetPath);
        }
    }
}
