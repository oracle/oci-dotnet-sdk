/*
 * Copyright (c) 2020, 2026, Oracle and/or its affiliates. All rights reserved.
 * This software is dual-licensed to you under the Universal Permissive License (UPL) 1.0 as shown at https://oss.oracle.com/licenses/upl or Apache License 2.0 as shown at http://www.apache.org/licenses/LICENSE-2.0. You may choose either license.
 */

﻿/*
 * Copyright (c) 2026, Oracle and/or its affiliates. All rights reserved.
 * This software is dual-licensed to you under the Universal Permissive License (UPL) 1.0 as shown at https://oss.oracle.com/licenses/upl or Apache License 2.0 as shown at http://www.apache.org/licenses/LICENSE-2.0. You may choose either license.
 */

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Oci.Common.Auth.Utils;
using Oci.Common.Http.Signing;
using Org.BouncyCastle.Crypto.Parameters;
using Xunit;

namespace Oci.Common.Auth
{
    public class CryptographyCompatibilityTests
    {
        [Theory]
        [InlineData("PKCS1")]
        [InlineData("PKCS8")]
        [InlineData("EncryptedPKCS8")]
        [Trait("Category", "Unit")]
        public void ImportedPrivateKeySignsDataThatDotNetCanVerify(string format)
        {
            using var rsa = RSA.Create(2048);
            const string password = "test-only-password";
            string pem;
            if (format == "PKCS1")
            {
                pem = rsa.ExportRSAPrivateKeyPem();
            }
            else if (format == "PKCS8")
            {
                pem = rsa.ExportPkcs8PrivateKeyPem();
            }
            else
            {
                pem = rsa.ExportEncryptedPkcs8PrivateKeyPem(password,
                    new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000));
            }

            var supplier = new PrivateKeySupplier(pem, format == "EncryptedPKCS8" ? password : null);
            var message = Encoding.UTF8.GetBytes("(request-target): get /20160918/instances");
            var signature = new SignatureSigner().sign(supplier.GetKey(), message);

            Assert.True(rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            message[0] ^= 1;
            Assert.False(rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }

        [Fact]
        [Trait("Category", "Unit")]
        public void SessionKeysProduceInteroperableSignaturesAndRefresh()
        {
            var supplier = new SessionKey();
            var pair = supplier.GetKeyPair();
            var publicKey = (RsaKeyParameters)pair.Public;
            Assert.True(publicKey.Modulus.BitLength >= 2048);

            using var rsa = RSA.Create();
            var encodedKey = Convert.FromBase64String(AuthUtils.GetBase64EncodedKey(publicKey));
            rsa.ImportSubjectPublicKeyInfo(encodedKey, out var bytesRead);
            Assert.Equal(encodedKey.Length, bytesRead);

            var message = Encoding.UTF8.GetBytes("federation request");
            var signature = new SignatureSigner().sign((RsaKeyParameters)pair.Private, message);
            Assert.True(rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

            supplier.RefreshKeys();
            Assert.NotEqual(publicKey.Modulus, ((RsaKeyParameters)supplier.GetKeyPair().Public).Modulus);
        }

        [Fact]
        [Trait("Category", "Unit")]
        public void PrivateKeyParserRejectsExcessiveAsn1Nesting()
        {
            // BER sequences nested beyond Bouncy Castle's default depth limit of 64.
            // Keep the fixture shallow enough to be safe even before that limit existed.
            var encoded = new byte[70 * 4];
            for (var i = 0; i < 70; i++)
            {
                encoded[i * 2] = 0x30;
                encoded[i * 2 + 1] = 0x80;
            }
            var pem = "-----BEGIN PRIVATE KEY-----\n" + Convert.ToBase64String(encoded)
                + "\n-----END PRIVATE KEY-----";

            var error = Assert.ThrowsAny<IOException>(() => new PrivateKeySupplier(pem).GetKey());
            Assert.Contains("depth", error.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(3600, true)]
        [InlineData(-3600, false)]
        [Trait("Category", "Unit")]
        public void TokenClaimsAndExpiryRemainReadable(int lifetimeSeconds, bool expectedValidity)
        {
            var expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + lifetimeSeconds;
            var payload = "{\"sub\":\"sdk-test\",\"exp\":" + expires + "}";
            var encodedPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var token = new SecurityTokenAdapter("eyJhbGciOiJub25lIn0." + encodedPayload + ".", null);

            Assert.Equal("sdk-test", token.GetStringClaim("sub"));
            Assert.Equal(expectedValidity, token.IsValid());
            Assert.Null(token.GetStringClaim("missing"));
        }
    }
}
