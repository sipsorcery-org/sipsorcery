//-----------------------------------------------------------------------------
// Filename: Crypto.cs
//
// Description: Encrypts and decrypts data.
//
// Author(s):
// Aaron Clauson
//
// History:
// 16 Jul 2005	Aaron Clauson	Created.
// 10 Sep 2009  Aaron Clauson   Updated to use RNGCryptoServiceProvider in place of Random.
// 20 Dec 2026  Claude          Random strings and Rand from RNGCryptoServiceProvider too, not a Random
//                              seeded from the tick count: they make SDES keys and ICE passwords.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Sys
{
    public class Crypto
    {
        // TODO: When .NET Standard and Framework support are deprecated these pragmas can be removed.
#pragma warning disable SYSLIB0001
#pragma warning disable SYSLIB0021
#pragma warning disable SYSLIB0023

        public const int DEFAULT_RANDOM_LENGTH = 10;    // Number of digits to return for default random numbers.
        public const int AES_KEY_SIZE = 32;
        public const int AES_IV_SIZE = 16;
        private const string CHARS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

        /// <summary>
        /// The largest multiple of the number of letters that fits in a byte. A random byte at or above it is
        /// discarded, so each letter is as likely as any other.
        /// </summary>
        private static readonly int RANDOM_STRING_BYTE_LIMIT = 256 - 256 % CHARS.Length;

        private static readonly ILogger logger = LogFactory.CreateLogger<Crypto>();

        /// <summary>
        /// The source of every random value here. It's thread safe, and its values can't be predicted from
        /// earlier ones or from the time, as a <see cref="Random"/> seeded from the tick count can.
        /// </summary>
        private static RNGCryptoServiceProvider m_randomProvider = new RNGCryptoServiceProvider();

        /// <summary>
        /// A random integer from 0 up to, but not including, <see cref="int.MaxValue"/>, the range of
        /// <see cref="Random.Next()"/>. It comes from a cryptographic random number generator.
        /// </summary>
        public static int Rand()
        {
            return Rand(int.MaxValue);
        }

        /// <summary>
        /// A random integer from 0 up to, but not including, <paramref name="maxValue"/>, or 0 when that is 0, as
        /// <see cref="Random.Next(int)"/> gives. It comes from a cryptographic random number generator.
        /// </summary>
        /// <param name="maxValue">The exclusive upper bound, 0 or more.</param>
        public static int Rand(int maxValue)
        {
            if (maxValue < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxValue), "The maximum value cannot be negative.");
            }

            return maxValue <= 1 ? 0 : GetRandomInt(0, maxValue - 1);
        }

        public static string SymmetricEncrypt(string key, string iv, string plainText)
        {
            if (plainText.IsNullOrBlank())
            {
                throw new ApplicationException("The plain text string cannot be empty in SymmetricEncrypt.");
            }

            return SymmetricEncrypt(key, iv, Encoding.UTF8.GetBytes(plainText));
        }

        public static string SymmetricEncrypt(string key, string iv, byte[] plainTextBytes)
        {
            if (key.IsNullOrBlank())
            {
                throw new ApplicationException("The key string cannot be empty in SymmetricEncrypt.");
            }
            else if (iv.IsNullOrBlank())
            {
                throw new ApplicationException("The initialisation vector cannot be empty in SymmetricEncrypt.");
            }
            else if (plainTextBytes == null)
            {
                throw new ApplicationException("The plain text string cannot be empty in SymmetricEncrypt.");
            }

            AesManaged aes = new AesManaged();
            ICryptoTransform encryptor = aes.CreateEncryptor(GetFixedLengthByteArray(key, AES_KEY_SIZE), GetFixedLengthByteArray(iv, AES_IV_SIZE));

            MemoryStream resultStream = new MemoryStream();
            CryptoStream cryptoStream = new CryptoStream(resultStream, encryptor, CryptoStreamMode.Write);
            cryptoStream.Write(plainTextBytes, 0, plainTextBytes.Length);
            cryptoStream.Close();

            return Convert.ToBase64String(resultStream.ToArray());
        }

        public static string SymmetricDecrypt(string key, string iv, string cipherText)
        {
            if (cipherText.IsNullOrBlank())
            {
                throw new ApplicationException("The cipher text string cannot be empty in SymmetricDecrypt.");
            }

            return SymmetricDecrypt(key, iv, Convert.FromBase64String(cipherText));
        }

        public static string SymmetricDecrypt(string key, string iv, byte[] cipherBytes)
        {
            if (key.IsNullOrBlank())
            {
                throw new ApplicationException("The key string cannot be empty in SymmetricDecrypt.");
            }
            else if (iv.IsNullOrBlank())
            {
                throw new ApplicationException("The initialisation vector cannot be empty in SymmetricDecrypt.");
            }
            else if (cipherBytes == null)
            {
                throw new ApplicationException("The cipher byte array cannot be empty in SymmetricDecrypt.");
            }

            AesManaged aes = new AesManaged();
            ICryptoTransform encryptor = aes.CreateDecryptor(GetFixedLengthByteArray(key, AES_KEY_SIZE), GetFixedLengthByteArray(iv, AES_IV_SIZE));

            MemoryStream cipherStream = new MemoryStream(cipherBytes);
            CryptoStream cryptoStream = new CryptoStream(cipherStream, encryptor, CryptoStreamMode.Read);
            StreamReader cryptoStreamReader = new StreamReader(cryptoStream);
            return cryptoStreamReader.ReadToEnd();
        }

        private static byte[] GetFixedLengthByteArray(string value, int length)
        {
            if (value.Length < length)
            {
                while (value.Length < length)
                {
                    value += 0x00;
                }
            }
            else if (value.Length > length)
            {
                value = value.Substring(0, length);
            }

            return Encoding.UTF8.GetBytes(value);
        }

        /// <summary>
        /// A random string of the upper case letters A to Z. The letters come from a cryptographic random number
        /// generator, each as likely as any other, so the string can be a secret, such as an ICE password: each
        /// letter carries log2(26), about 4.7, bits.
        /// </summary>
        /// <param name="length">The number of letters.</param>
        public static string GetRandomString(int length)
        {
            char[] buffer = new char[length];
            byte[] randomBytes = new byte[length + 8];
            int count = 0;

            while (count < length)
            {
                m_randomProvider.GetBytes(randomBytes);

                for (int i = 0; i < randomBytes.Length && count < length; i++)
                {
                    if (randomBytes[i] < RANDOM_STRING_BYTE_LIMIT)
                    {
                        buffer[count++] = CHARS[randomBytes[i] % CHARS.Length];
                    }
                }
            }

            return new string(buffer);
        }

        public static string GetRandomString()
        {
            return GetRandomString(DEFAULT_RANDOM_LENGTH);
        }

        /// <summary>
        /// Returns a 10 digit random number.
        /// </summary>
        /// <returns></returns>
        public static int GetRandomInt()
        {
            return GetRandomInt(DEFAULT_RANDOM_LENGTH);
        }

        /// <summary>
        /// Returns a random number of a specified length.
        /// </summary>
        public static int GetRandomInt(int length)
        {
            int randomStart = 1000000000;
            int randomEnd = Int32.MaxValue;

            if (length > 0 && length < DEFAULT_RANDOM_LENGTH)
            {
                randomStart = Convert.ToInt32(Math.Pow(10, length - 1));
                randomEnd = Convert.ToInt32(Math.Pow(10, length) - 1);
            }

            return GetRandomInt(randomStart, randomEnd);
        }

        public static Int32 GetRandomInt(Int32 minValue, Int32 maxValue)
        {

            if (minValue > maxValue)
            {
                throw new ArgumentOutOfRangeException("minValue");
            }
            else if (minValue == maxValue)
            {
                return minValue;
            }

            Int64 diff = maxValue - minValue + 1;
            int attempts = 0;
            while (attempts < 10)
            {
                byte[] uint32Buffer = new byte[4];
                m_randomProvider.GetBytes(uint32Buffer);
                UInt32 rand = BitConverter.ToUInt32(uint32Buffer, 0);

                Int64 max = (1 + (Int64)UInt32.MaxValue);
                Int64 remainder = max % diff;
                if (rand <= max - remainder)
                {
                    return (Int32)(minValue + (rand % diff));
                }
                attempts++;
            }
            throw new ApplicationException("GetRandomInt did not return an appropriate random number within 10 attempts.");
        }

        public static UInt16 GetRandomUInt16()
        {
            byte[] uint16Buffer = new byte[2];
            m_randomProvider.GetBytes(uint16Buffer);
            return BitConverter.ToUInt16(uint16Buffer, 0);
        }

        public static UInt32 GetRandomUInt(bool noZero = false)
        {
            byte[] uint32Buffer = new byte[4];
            m_randomProvider.GetBytes(uint32Buffer);
            var randomUint = BitConverter.ToUInt32(uint32Buffer, 0);

            if(noZero && randomUint == 0)
            {
                m_randomProvider.GetBytes(uint32Buffer);
                randomUint = BitConverter.ToUInt32(uint32Buffer, 0);
            }

            return randomUint;
        }

        public static UInt64 GetRandomULong()
        {
            byte[] uint64Buffer = new byte[8];
            m_randomProvider.GetBytes(uint64Buffer);
            return BitConverter.ToUInt64(uint64Buffer, 0);
        }

        public static byte[] createRandomSalt(int length)
        {
            byte[] randBytes = new byte[length];
            m_randomProvider.GetBytes(randBytes);
            return randBytes;
        }

        /// <summary>
        /// This version reads the whole file in at once. This is not great since it can consume
        /// a lot of memory if the file is large. However a buffered approach generates
        /// different hashes across different platforms.
        /// </summary>
        /// <param name="filepath"></param>
        /// <returns></returns>
        public static string GetHash(string filepath)
        {
            // Check and then attempt to open the plain-text stream.
            FileStream fileStream = GetFileStream(filepath);

            // Encrypt the file using its hash as the key.
            SHA1 shaM = new SHA1Managed();

            // Buffer to read in plain text blocks.
            byte[] fileBuffer = new byte[fileStream.Length];
#if NET9_0_OR_GREATER
            fileStream.ReadExactly(fileBuffer, 0, (int)fileStream.Length);
#else
            fileStream.Read(fileBuffer, 0, (int)fileStream.Length);
#endif
            fileStream.Close();

            byte[] overallHash = shaM.ComputeHash(fileBuffer);

            return Convert.ToBase64String(overallHash);
        }

        /// <summary>
        /// Used by methods wishing to perform a hash operation on a file. This method
        /// will perform a number of checks and if happy return a read only file stream.
        /// </summary>
        /// <param name="filepath">The path to the input file for the hash operation.</param>
        /// <returns>A read only file stream for the file or throws an exception if there is a problem.</returns>
        private static FileStream GetFileStream(string filepath)
        {
            // Check that the file exists.
            if (!File.Exists(filepath))
            {
                logger.LogError("Cannot open a non-existent file for a hash operation, {FilePath}.",  filepath);
                throw new IOException($"Cannot open a non-existent file for a hash operation, {filepath}.");
            }

            // Open the file.
            FileStream inputStream = File.OpenRead(filepath);

            if (inputStream.Length == 0)
            {
                inputStream.Close();
                logger.LogError("Cannot perform a hash operation on an empty file, {FilePath}.", filepath);
                throw new IOException($"Cannot perform a hash operation on an empty file, {filepath}.");
            }

            return inputStream;
        }

        /// <summary>
        /// Gets an "X2" string representation of a random number.
        /// </summary>
        /// <param name="byteLength">The byte length of the random number string to obtain.</param>
        /// <returns>A string representation of the random number. It will be twice the length of byteLength.</returns>
        public static string GetRandomByteString(int byteLength)
        {
            byte[] myKey = new byte[byteLength];
            m_randomProvider.GetBytes(myKey);
            string sessionID = null;
            myKey.ToList().ForEach(b => sessionID += b.ToString("x2"));
            return sessionID;
        }

        /// <summary>
        /// Fills a buffer with random bytes.
        /// </summary>
        /// <param name="buffer">The buffer to fill.</param>
        public static void GetRandomBytes(byte[] buffer)
        {
            m_randomProvider.GetBytes(buffer);
        }

        public static byte[] GetSHAHash(params string[] values)
        {
            SHA1 sha = new SHA1Managed();
            string plainText = null;
            foreach (string value in values)
            {
                plainText += value;
            }
            return sha.ComputeHash(Encoding.UTF8.GetBytes(plainText));
        }

        public static string GetSHAHashAsString(params string[] values)
        {
            return Convert.ToBase64String(GetSHAHash(values));
        }

        /// <summary>
        /// Returns the hash with each byte as an X2 string. This is useful for situations where
        /// the hash needs to only contain safe ASCII characters.
        /// </summary>
        /// <param name="values">The list of string to concatenate and hash.</param>
        /// <returns>A string with "safe" (0-9 and A-F) characters representing the hash.</returns>
        public static string GetSHAHashAsHex(params string[] values)
        {
            byte[] hash = GetSHAHash(values);
            string hashStr = null;
            hash.ToList().ForEach(b => hashStr += b.ToString("x2"));
            return hashStr;
        }

        /// <summary>
        /// Gets the HSA256 hash of an arbitrary buffer.
        /// </summary>
        /// <param name="buffer">The buffer to hash.</param>
        /// <returns>A hex string representing the hashed buffer.</returns>
        public static string GetSHA256Hash(byte[] buffer)
        {
            using(SHA256Managed sha256 = new SHA256Managed())
            {
                return sha256.ComputeHash(buffer).HexStr();
            }
        }

        /// <summary>
        /// Attempts to load an X509 certificate from a Windows OS certificate store.
        /// </summary>
        /// <param name="storeLocation">The certificate store to load from, can be CurrentUser or LocalMachine.</param>
        /// <param name="certificateSubject">The subject name of the certificate to attempt to load.</param>
        /// <param name="checkValidity">Checks if the certificate is current and has a verifiable certificate issuer list. Should be
        /// set to false for self issued certificates.</param>
        /// <returns>A certificate object if the load is successful otherwise null.</returns>
        public static X509Certificate2 LoadCertificate(StoreLocation storeLocation, string certificateSubject, bool checkValidity)
        {
            X509Store store = new X509Store(storeLocation);
            logger.LogDebug("Certificate store {StoreLocation} opened", store.Location);
            store.Open(OpenFlags.OpenExistingOnly);
            X509Certificate2Collection collection = store.Certificates.Find(X509FindType.FindBySubjectName, certificateSubject, checkValidity);
            if (collection != null && collection.Count > 0)
            {
                X509Certificate2 serverCertificate = collection[0];
                bool verifyCert = serverCertificate.Verify();
                logger.LogDebug("X509 certificate loaded from current user store, subject={Subject}, valid={Valid}.", serverCertificate.Subject, verifyCert);
                return serverCertificate;
            }
            else
            {
                logger.LogWarning("X509 certificate with subject name={CertificateSubject}, not found in {StoreLocation} store.", certificateSubject, store.Location);
                return null;
            }
        }
    }

#pragma warning restore SYSLIB0001
#pragma warning restore SYSLIB0021
#pragma warning restore SYSLIB0023
}
