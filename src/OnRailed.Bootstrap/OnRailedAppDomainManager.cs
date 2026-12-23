using System;

namespace OnRailed.Bootstrap
{
    public sealed class OnRailedAppDomainManager : AppDomainManager
    {
        public override void InitializeNewDomain(AppDomainSetup appDomainInfo)
        {
            base.InitializeNewDomain(appDomainInfo);

            try
            {
                string gameRoot = AppDomain.CurrentDomain.BaseDirectory;
                BootstrapLog.Initialize(gameRoot);
                BootstrapLog.Info(
                    "Bootstrap",
                    "InitializeNewDomain fired. GameRoot=" + gameRoot +
                    ", CLR=" + Environment.Version +
                    ", x64=" + Environment.Is64BitProcess);

                BootstrapHooks.ConfigurePaths(gameRoot);
                AppDomain.CurrentDomain.AssemblyResolve += BootstrapHooks.ResolveCoreOrGame;

                BootstrapHooks.InstallHooks();
            }
            catch (Exception ex)
            {
                BootstrapLog.Error("Bootstrap", "Failed during InitializeNewDomain.", ex);
                BootstrapLog.FlushFallback(ex);
                Environment.Exit(1);
            }
        }
    }
}
