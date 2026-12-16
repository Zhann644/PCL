using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace PCL2Unlock
{
    internal static class DeveloperKeyExtractor
    {
        public static string? TryExtract(ModuleDefMD module, MethodDef? getter)
        {
            var candidates = new List<string>();
            var passwords = new List<string> { DeveloperKeyCodec.DefaultPassword };

            if (getter != null)
            {
                // 1) 2.99.1.x 的 RequiredDeveloperKey 常量。
                foreach (FieldDef field in getter.DeclaringType.Fields)
                {
                    if (field.HasConstant && field.Constant?.Value is string value)
                    {
                        if (field.Name.String.IndexOf("DeveloperKey", StringComparison.OrdinalIgnoreCase) >= 0)
                            AddCandidate(candidates, value);
                        if (field.Name.String.IndexOf("Password", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            field.Name.String.IndexOf("Encrypt", StringComparison.OrdinalIgnoreCase) >= 0)
                            AddPassword(passwords, value);
                    }
                }

                // 2) 直接从属性 getter 的字符串中提取；即便常量字段未来被删掉也能用。
                if (getter.HasBody)
                {
                    var instructions = getter.Body.Instructions;
                    foreach (Instruction instruction in instructions)
                    {
                        if (instruction.OpCode.Code == Code.Ldstr && instruction.Operand is string value)
                        {
                            AddCandidate(candidates, value);
                            if (value.Length <= 64) AddPassword(passwords, value);
                        }
                    }

                    // 3) 找到 AesDecrypt 调用，回溯它前面的 ldstr，按调用顺序尝试。
                    for (int i = 0; i < instructions.Count; i++)
                    {
                        if (instructions[i].OpCode.Code != Code.Call &&
                            instructions[i].OpCode.Code != Code.Callvirt) continue;
                        if (!(instructions[i].Operand is IMethod called) ||
                            called.Name.String.IndexOf("AesDecrypt", StringComparison.OrdinalIgnoreCase) < 0) continue;

                        var strings = new List<string>();
                        for (int j = i - 1; j >= Math.Max(0, i - 12); j--)
                        {
                            if (instructions[j].OpCode.Code == Code.Ldstr && instructions[j].Operand is string value)
                                strings.Insert(0, value);
                        }

                        for (int c = 0; c < strings.Count; c++)
                        {
                            for (int p = 0; p < strings.Count; p++)
                            {
                                if (c == p) continue;
                                AddCandidate(candidates, strings[c]);
                                AddPassword(passwords, strings[p]);
                            }
                        }
                    }
                }
            }

            // 如果属性名存在但所在类型没有相关字段，再全程序集找带 "DeveloperKey" 名称的常量。
            if (candidates.Count == 0)
            {
                foreach (TypeDef type in module.GetTypes())
                {
                    foreach (FieldDef field in type.Fields)
                    {
                        if (!field.HasConstant || !(field.Constant?.Value is string value)) continue;
                        if (field.Name.String.IndexOf("DeveloperKey", StringComparison.OrdinalIgnoreCase) >= 0)
                            AddCandidate(candidates, value);
                    }
                }
            }

            foreach (string password in passwords.Distinct(StringComparer.Ordinal))
            {
                foreach (string candidate in candidates.Distinct(StringComparer.Ordinal))
                {
                    if (DeveloperKeyCodec.TryDecrypt(candidate, password, out string plain)) return plain;
                }
            }

            return null;
        }

        private static void AddCandidate(List<string> candidates, string? value)
        {
            if (DeveloperKeyCodec.LooksLikeCipher(value)) candidates.Add(value!.Trim());
        }

        private static void AddPassword(List<string> passwords, string? value)
        {
            if (string.IsNullOrEmpty(value) || value!.Length > 64) return;
            if (DeveloperKeyCodec.LooksLikeCipher(value)) return;
            passwords.Add(value);
        }
    }
}
