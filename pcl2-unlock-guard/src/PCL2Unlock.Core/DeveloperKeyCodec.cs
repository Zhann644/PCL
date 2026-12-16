using System;
using System.Security.Cryptography;
using System.Text;

namespace PCL2Unlock
{
    /// <summary>
    /// PCL 2.99.1.x 用 AesDecrypt(密文, "EncryptKey") 验证开发者密钥。
    /// 密文格式：base64(版本 | IV(16) | AES-256-CBC/PKCS7 密文 | HMAC-SHA256 前 4 字节)。
    /// </summary>
    public static class DeveloperKeyCodec
    {
        public const string DefaultPassword = "EncryptKey";

        public static bool TryDecrypt(string cipherBase64, string password, out string plaintext)
        {
            plaintext = "";
            if (string.IsNullOrEmpty(cipherBase64) || string.IsNullOrEmpty(password)) return false;

            byte[] blob;
            try
            {
                blob = Convert.FromBase64String(cipherBase64.Trim());
            }
            catch (FormatException)
            {
                return false;
            }

            // 1 字节版本 + 16 字节 IV + 至少一个 AES 块 + 4 字节 HMAC
            if (blob.Length < 1 + 16 + 16 + 4) return false;
            if (blob[0] != 1) return false;

            byte[] iv = new byte[16];
            Buffer.BlockCopy(blob, 1, iv, 0, iv.Length);

            int dataLength = blob.Length - 17;
            byte[] data = new byte[dataLength];
            Buffer.BlockCopy(blob, 17, data, 0, dataLength);

            // 末尾 4 字节被称作者称为“校验”，实现里是 HMAC-SHA256 结果的前 4 字节。
            byte[] expectedTag = new byte[4];
            Buffer.BlockCopy(data, data.Length - 4, expectedTag, 0, 4);

            byte[] macInput = new byte[blob.Length - 4];
            Buffer.BlockCopy(blob, 0, macInput, 0, macInput.Length);

            using (SHA256 sha = SHA256.Create())
            using (HMACSHA256 hmac = new HMACSHA256(sha.ComputeHash(Encoding.UTF8.GetBytes("AES-HMAC|" + password))))
            {
                byte[] actual = hmac.ComputeHash(macInput);
                for (int i = 0; i < 4; i++)
                {
                    if ((byte)(actual[i] ^ expectedTag[i]) != 0) return false;
                }

                byte[] key = sha.ComputeHash(Encoding.UTF8.GetBytes(password));
                byte[] cipher = new byte[data.Length - 4];
                Buffer.BlockCopy(data, 0, cipher, 0, cipher.Length);

                using (Aes aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.BlockSize = 128;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = key;
                    aes.IV = iv;

                    try
                    {
                        using (ICryptoTransform decryptor = aes.CreateDecryptor())
                        {
                            byte[] plain = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
                            plaintext = new UTF8Encoding(false, true).GetString(plain);
                            return plaintext.Length > 0;
                        }
                    }
                    catch (CryptographicException)
                    {
                        return false;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                }
            }
        }

        internal static bool LooksLikeCipher(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value!.Trim();
            if (trimmed.Length < 40 || trimmed.Length % 4 != 0) return false;
            foreach (char c in trimmed)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                          (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=';
                if (!ok) return false;
            }
            return true;
        }
    }

}
