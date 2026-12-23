using System;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace OnRailed.GameBridge.Symbols
{
    /// <summary>
    /// Extracts the inner encrypted UnrailedPC PE payload from UnrailedGame.exe using Mono.Cecil metadata inspection
    /// and a pure C# 3-pass PCG32 decryptor without loading or executing UnrailedGame.exe.
    /// </summary>
    public static class UnrailedPackerDecryptor
    {
        private const ulong PcgMultiplier = 6364136223846793005UL;

        public static byte[] ExtractUnrailedPcBytes(string unrailedGameExePath)
        {
            if (string.IsNullOrEmpty(unrailedGameExePath))
            {
                throw new ArgumentException("Executable path must be non-empty.", nameof(unrailedGameExePath));
            }

            if (!File.Exists(unrailedGameExePath))
            {
                throw new FileNotFoundException("UnrailedGame.exe not found.", unrailedGameExePath);
            }

            string base64Payload = null;
            uint seed = 0;
            bool seedFound = false;

            using (AssemblyDefinition obfAsm = AssemblyDefinition.ReadAssembly(unrailedGameExePath))
            {
                // If already an unpacked UnrailedPC binary, return raw file bytes directly.
                if (string.Equals(obfAsm.Name.Name, "UnrailedPC", StringComparison.Ordinal))
                {
                    return File.ReadAllBytes(unrailedGameExePath);
                }

                foreach (TypeDefinition type in obfAsm.MainModule.Types)
                {
                    foreach (MethodDefinition method in type.Methods)
                    {
                        if (!method.IsConstructor || !method.IsStatic || !method.HasBody)
                        {
                            continue;
                        }

                        string localPayload = null;
                        uint localSeed = 0;
                        bool localSeedFound = false;

                        var instructions = method.Body.Instructions;
                        for (int i = 0; i < instructions.Count; i++)
                        {
                            Instruction ins = instructions[i];
                            if (ins.OpCode == OpCodes.Ldstr && ins.Operand is string str && str.Length > 100000)
                            {
                                localPayload = str;
                            }
                            else if (TryReadInt32Literal(ins, out int literal) &&
                                     i + 1 < instructions.Count &&
                                     instructions[i + 1].OpCode == OpCodes.Stsfld &&
                                     instructions[i + 1].Operand is FieldReference fr &&
                                     fr.FieldType.FullName == "System.UInt32")
                            {
                                localSeed = unchecked((uint)literal);
                                localSeedFound = true;
                            }
                        }

                        if (!string.IsNullOrEmpty(localPayload) && localSeedFound)
                        {
                            base64Payload = localPayload;
                            seed = localSeed;
                            seedFound = true;
                            break;
                        }
                    }

                    if (seedFound)
                    {
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(base64Payload) || !seedFound)
            {
                throw new InvalidOperationException(
                    "Could not locate encrypted UnrailedPC payload or PCG32 seed in '" + unrailedGameExePath + "'.");
            }

            byte[] encrypted = Convert.FromBase64String(base64Payload);
            return DecryptThreePassPcg32(encrypted, seed);
        }

        private static byte[] DecryptThreePassPcg32(byte[] encrypted, uint seed)
        {
            var data = (byte[])encrypted.Clone();

            // Pass 1: XOR with PCG32 stream (seed + 1)
            ulong state = InitPcgState(unchecked(seed + 1u));
            for (int i = 0; i < data.Length; i++)
            {
                data[i] ^= NextPcgByte(ref state);
            }

            // Pass 2: Subtract PCG32 stream (seed + 2)
            state = InitPcgState(unchecked(seed + 2u));
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = unchecked((byte)(data[i] - NextPcgByte(ref state)));
            }

            // Pass 3: XOR with PCG32 stream (seed)
            state = InitPcgState(seed);
            for (int i = 0; i < data.Length; i++)
            {
                data[i] ^= NextPcgByte(ref state);
            }

            return data;
        }

        private static ulong InitPcgState(uint initSeq)
        {
            unchecked
            {
                ulong state = 0UL;
                const ulong inc = 1UL;
                state = state * PcgMultiplier + inc;
                state += initSeq;
                state = state * PcgMultiplier + inc;
                return state;
            }
        }

        private static byte NextPcgByte(ref ulong state)
        {
            unchecked
            {
                const ulong inc = 1UL;
                state = state * PcgMultiplier + inc;
                uint xorshifted = (uint)(((state >> 18) ^ state) >> 27);
                int rot = (int)(state >> 59);
                uint result = (xorshifted >> (rot & 31)) | (xorshifted << ((-rot) & 31));
                return (byte)(result & 0xFFu);
            }
        }

        private static bool TryReadInt32Literal(Instruction ins, out int value)
        {
            if (ins.OpCode == OpCodes.Ldc_I4 && ins.Operand is int i32)
            {
                value = i32;
                return true;
            }
            if (ins.OpCode == OpCodes.Ldc_I4_S && ins.Operand is sbyte i8)
            {
                value = i8;
                return true;
            }
            value = 0;
            return false;
        }
    }
}
