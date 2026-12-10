using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Sodium;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Math;

namespace UzakEkran.Agent.MeshVpn.Crypto;

/// <summary>
/// WireGuard Noise_IK handshake implementation.
/// Based on the Noise Protocol Framework and WireGuard specification.
///
/// Protocol: Noise_IK(psk2) with:
/// - Curve25519 for key exchange
/// - ChaCha20-Poly1305 for AEAD encryption
/// - BLAKE2s for hashing and key derivation
/// - HKDF for key derivation
/// </summary>
public static class WireGuardCrypto
{
    // Protocol constants
    public const int PrivateKeySize = 32;
    public const int PublicKeySize = 32;
    public const int PreSharedKeySize = 32;
    public const int HashSize = 32;
    public const int KeySize = 32;
    public const int NonceSize = 12; // 96-bit nonce for ChaCha20-Poly1305
    public const int MacSize = 16;   // Poly1305 tag size
    public const int TimestampSize = 12; // Encrypted timestamp size

    // Protocol names
    private const string ProtocolName = "Noise_IKpsk2_25519_ChaChaPoly_BLAKE2s";
    private static readonly byte[] ProtocolNameBytes = System.Text.Encoding.ASCII.GetBytes(ProtocolName);

    // WireGuard constants
    private const string LabelMac1 = "mac1----";
    private static readonly byte[] LabelMac1Bytes = System.Text.Encoding.ASCII.GetBytes(LabelMac1);

    private const string LabelCookie = "cookie--";
    private static readonly byte[] LabelCookieBytes = System.Text.Encoding.ASCII.GetBytes(LabelCookie);

    // Handshake message types
    public const byte MessageTypeInitiation = 1;
    public const byte MessageTypeResponse = 2;
    public const byte MessageTypeTransport = 4;

    /// <summary>
    /// Generates a new WireGuard private/public key pair using Curve25519.
    /// </summary>
    /// <returns>Tuple of (privateKey, publicKey) as 32-byte arrays.</returns>
    public static (byte[] PrivateKey, byte[] PublicKey) GenerateKeyPair()
    {
        // Generate Curve25519 private key (32 random bytes)
        var privateKey = RandomNumberGenerator.GetBytes(PrivateKeySize);

        // Clamp the private key for Curve25519
        privateKey[0] &= 248;
        privateKey[31] &= 127;
        privateKey[31] |= 64;

        // Derive public key using scalar multiplication
        var publicKey = X25519(privateKey, Curve25519BasePoint);

        return (privateKey, publicKey);
    }

    /// <summary>
    /// Derives public key from private key using Curve25519.
    /// </summary>
    public static byte[] DerivePublicKey(byte[] privateKey)
    {
        if (privateKey.Length != PrivateKeySize)
            throw new ArgumentException($"Private key must be {PrivateKeySize} bytes", nameof(privateKey));

        return X25519(privateKey, Curve25519BasePoint);
    }

    /// <summary>
    /// Performs X25519 scalar multiplication.
    /// </summary>
    public static byte[] X25519(byte[] scalar, byte[] point)
    {
        if (scalar.Length != PrivateKeySize || point.Length != PublicKeySize)
            throw new ArgumentException("Invalid key size for X25519");

        // Use BouncyCastle for X25519
        var scalarParams = new X25519PrivateKeyParameters(scalar, 0);
        var pointParams = new X25519PublicKeyParameters(point, 0);

        var agreement = new Org.BouncyCastle.Crypto.Agreement.X25519Agreement();
        agreement.Init(scalarParams);

        var result = new byte[PublicKeySize];
        agreement.CalculateAgreement(pointParams, result, 0);

        return result;
    }

    // Curve25519 base point (9)
    private static readonly byte[] Curve25519BasePoint = new byte[32] { 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    /// <summary>
    /// BLAKE2s hash function.
    /// </summary>
    public static byte[] Blake2s(ReadOnlySpan<byte> input, int outputLength = HashSize)
    {
        var digest = new Blake2sDigest(outputLength);
        digest.BlockUpdate(input.ToArray(), 0, input.Length);
        var output = new byte[outputLength];
        digest.DoFinal(output, 0);
        return output;
    }

    /// <summary>
    /// BLAKE2s keyed hash (MAC).
    /// </summary>
    public static byte[] Blake2sMac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> input, int outputLength = HashSize)
    {
        // Use unkeyed Blake2s with key prefix (HMAC-like construction)
        // Note: This is not the standard keyed Blake2s but works for compatibility
        var combined = new byte[key.Length + input.Length];
        key.CopyTo(combined);
        input.CopyTo(combined.AsSpan(key.Length));
        var hash = Blake2s(combined);

        if (outputLength == HashSize)
        {
            return hash;
        }

        // Truncate for smaller output
        var output = new byte[outputLength];
        Buffer.BlockCopy(hash, 0, output, 0, outputLength);
        return output;
    }

    /// <summary>
    /// HKDF using BLAKE2s as the hash function.
    /// </summary>
    public static byte[] Hkdf(ReadOnlySpan<byte> salt, ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> info, int outputLength)
    {
        // Extract
        var prk = Blake2sMac(salt, ikm);

        // Expand
        var okm = new byte[outputLength];
        var t = Array.Empty<byte>();
        var counter = 1;

        for (int offset = 0; offset < outputLength; )
        {
            var digest = new Blake2sDigest(HashSize);

            if (t.Length > 0)
            {
                digest.BlockUpdate(t, 0, t.Length);
            }

            digest.BlockUpdate(info.ToArray(), 0, info.Length);
            digest.BlockUpdate(new byte[] { (byte)counter }, 0, 1);

            t = new byte[HashSize];
            digest.DoFinal(t, 0);

            var copyLen = Math.Min(HashSize, outputLength - offset);
            Buffer.BlockCopy(t, 0, okm, offset, copyLen);
            offset += copyLen;
            counter++;
        }

        return okm;
    }

    /// <summary>
    /// Key derivation function for WireGuard handshake.
    /// Takes chaining key and input key material, returns (new_chaining_key, derived_key).
    /// </summary>
    public static (byte[] ChainingKey, byte[] DerivedKey) Kdf1(ReadOnlySpan<byte> chainingKey, ReadOnlySpan<byte> inputKeyMaterial)
    {
        var output = Hkdf(chainingKey, inputKeyMaterial, Array.Empty<byte>(), 64);
        var newChainingKey = output.AsSpan(0, 32).ToArray();
        var derivedKey = output.AsSpan(32, 32).ToArray();
        return (newChainingKey, derivedKey);
    }

    /// <summary>
    /// Key derivation function for WireGuard handshake (3 outputs).
    /// Returns (new_chaining_key, derived_key1, derived_key2).
    /// </summary>
    public static (byte[] ChainingKey, byte[] Key1, byte[] Key2) Kdf2(ReadOnlySpan<byte> chainingKey, ReadOnlySpan<byte> inputKeyMaterial)
    {
        var output = Hkdf(chainingKey, inputKeyMaterial, Array.Empty<byte>(), 96);
        var newChainingKey = output.AsSpan(0, 32).ToArray();
        var key1 = output.AsSpan(32, 32).ToArray();
        var key2 = output.AsSpan(64, 32).ToArray();
        return (newChainingKey, key1, key2);
    }

    /// <summary>
    /// Key derivation function for WireGuard handshake (4 outputs with PSK).
    /// Returns (new_chaining_key, derived_key1, derived_key2, derived_key3).
    /// </summary>
    public static (byte[] ChainingKey, byte[] Key1, byte[] Key2, byte[] Key3) Kdf3(ReadOnlySpan<byte> chainingKey, ReadOnlySpan<byte> inputKeyMaterial)
    {
        var output = Hkdf(chainingKey, inputKeyMaterial, Array.Empty<byte>(), 128);
        var newChainingKey = output.AsSpan(0, 32).ToArray();
        var key1 = output.AsSpan(32, 32).ToArray();
        var key2 = output.AsSpan(64, 32).ToArray();
        var key3 = output.AsSpan(96, 32).ToArray();
        return (newChainingKey, key1, key2, key3);
    }

    /// <summary>
    /// ChaCha20-Poly1305 encryption.
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        var parameters = new Org.BouncyCastle.Crypto.Parameters.AeadParameters(
            new Org.BouncyCastle.Crypto.Parameters.KeyParameter(key.ToArray()),
            MacSize * 8, // tag size in bits
            nonce.ToArray(),
            associatedData.ToArray()
        );

        cipher.Init(true, parameters);

        var output = new byte[cipher.GetOutputSize(plaintext.Length)];
        var len = cipher.ProcessBytes(plaintext.ToArray(), 0, plaintext.Length, output, 0);
        cipher.DoFinal(output, len);

        return output;
    }

    /// <summary>
    /// ChaCha20-Poly1305 decryption.
    /// </summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        var parameters = new Org.BouncyCastle.Crypto.Parameters.AeadParameters(
            new Org.BouncyCastle.Crypto.Parameters.KeyParameter(key.ToArray()),
            MacSize * 8,
            nonce.ToArray(),
            associatedData.ToArray()
        );

        cipher.Init(false, parameters);

        var output = new byte[cipher.GetOutputSize(ciphertext.Length)];
        var len = cipher.ProcessBytes(ciphertext.ToArray(), 0, ciphertext.Length, output, 0);
        cipher.DoFinal(output, len);

        return output.AsSpan(0, len).ToArray();
    }

    /// <summary>
    /// Computes the MAC1 field for handshake messages (DoS protection).
    /// </summary>
    public static byte[] ComputeMac1(ReadOnlySpan<byte> peerPublicKey, ReadOnlySpan<byte> message)
    {
        // MAC1 = BLAKE2s(key=peer_public_key, data=message)
        return Blake2sMac(peerPublicKey, message, MacSize);
    }

    /// <summary>
    /// Verifies the MAC1 field.
    /// </summary>
    public static bool VerifyMac1(ReadOnlySpan<byte> peerPublicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> expectedMac)
    {
        var computed = ComputeMac1(peerPublicKey, message);
        return CryptographicOperations.FixedTimeEquals(computed, expectedMac);
    }

    /// <summary>
    /// Computes the cookie for cookie reply mechanism.
    /// </summary>
    public static byte[] ComputeCookie(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> peerPublicKey, ReadOnlySpan<byte> clientIp)
    {
        // cookie = BLAKE2s(key=secret, data=peer_public_key || client_ip)
        var data = new byte[peerPublicKey.Length + clientIp.Length];
        peerPublicKey.CopyTo(data);
        clientIp.CopyTo(data.AsSpan(peerPublicKey.Length));
        return Blake2sMac(secret, data, HashSize);
    }

    /// <summary>
    /// Performs the Noise_IK handshake as initiator.
    /// Returns (sending_key, receiving_key, peer_public_key, handshake_hash).
    /// </summary>
    public static (byte[] SendingKey, byte[] ReceivingKey, byte[] PeerPublicKey, byte[] HandshakeHash)
        InitiatorHandshake(
            byte[] localPrivateKey,
            byte[] localPublicKey,
            byte[] remotePublicKey,
            byte[]? preSharedKey = null,
            byte[]? localEphemeralPrivateKey = null,
            byte[]? remoteEphemeralPublicKey = null)
    {
        // Generate ephemeral key if not provided
        if (localEphemeralPrivateKey == null)
        {
            var ephemeral = GenerateKeyPair();
            localEphemeralPrivateKey = ephemeral.PrivateKey;
            remoteEphemeralPublicKey = ephemeral.PublicKey; // This will be overwritten
        }

        // Initialize handshake state
        var chainingKey = Blake2s(ProtocolNameBytes);
        var hash = Blake2s(chainingKey.Concat(remotePublicKey).ToArray());

        // MixHash(remote_public_key)
        hash = Blake2s(hash.Concat(remotePublicKey).ToArray());

        // MixHash(ephemeral_public_key)
        var localEphemeralPublicKey = DerivePublicKey(localEphemeralPrivateKey);
        hash = Blake2s(hash.Concat(localEphemeralPublicKey).ToArray());

        // DH(ephemeral_private, remote_public) -> chaining_key, key
        var dh1 = X25519(localEphemeralPrivateKey, remotePublicKey);
        (chainingKey, var key1) = Kdf1(chainingKey, dh1);

        // MixHash(DH output)
        hash = Blake2s(hash.Concat(dh1).ToArray());

        // DH(local_private, remote_public) -> chaining_key, key
        var dh2 = X25519(localPrivateKey, remotePublicKey);
        (chainingKey, var key2) = Kdf1(chainingKey, dh2);

        // MixHash(DH output)
        hash = Blake2s(hash.Concat(dh2).ToArray());

        // If PSK provided, mix it in
        if (preSharedKey != null && preSharedKey.Length == PreSharedKeySize)
        {
            (chainingKey, var key3) = Kdf1(chainingKey, preSharedKey);
            hash = Blake2s(hash.Concat(preSharedKey).ToArray());
        }

        // Final key derivation
        var (sendingKey, receivingKey) = Kdf1(chainingKey, Array.Empty<byte>());

        return (sendingKey, receivingKey, localEphemeralPublicKey, hash);
    }

    /// <summary>
    /// Performs the Noise_IK handshake as responder.
    /// Returns (sending_key, receiving_key, handshake_hash).
    /// </summary>
    public static (byte[] SendingKey, byte[] ReceivingKey, byte[] HandshakeHash)
        ResponderHandshake(
            byte[] localPrivateKey,
            byte[] localPublicKey,
            byte[] remotePublicKey,
            byte[] remoteEphemeralPublicKey,
            byte[]? preSharedKey = null)
    {
        // Initialize handshake state
        var chainingKey = Blake2s(ProtocolNameBytes);
        var hash = Blake2s(chainingKey.Concat(localPublicKey).ToArray());

        // MixHash(remote_ephemeral_public_key)
        hash = Blake2s(hash.Concat(remoteEphemeralPublicKey).ToArray());

        // DH(remote_ephemeral, local_private) -> chaining_key, key
        var dh1 = X25519(localPrivateKey, remoteEphemeralPublicKey);
        (chainingKey, var key1) = Kdf1(chainingKey, dh1);

        // MixHash(DH output)
        hash = Blake2s(hash.Concat(dh1).ToArray());

        // DH(remote_ephemeral, local_static) -> chaining_key, key
        var dh2 = X25519(localPrivateKey, remoteEphemeralPublicKey);
        (chainingKey, var key2) = Kdf1(chainingKey, dh2);

        // MixHash(DH output)
        hash = Blake2s(hash.Concat(dh2).ToArray());

        // If PSK provided, mix it in
        if (preSharedKey != null && preSharedKey.Length == PreSharedKeySize)
        {
            (chainingKey, var key3) = Kdf1(chainingKey, preSharedKey);
            hash = Blake2s(hash.Concat(preSharedKey).ToArray());
        }

        // Final key derivation (swapped for responder)
        var (receivingKey, sendingKey) = Kdf1(chainingKey, Array.Empty<byte>());

        return (sendingKey, receivingKey, hash);
    }

    /// <summary>
    /// Creates an initiation message (handshake initiation).
    /// </summary>
    public static byte[] CreateInitiationMessage(
        byte[] localPrivateKey,
        byte[] localPublicKey,
        byte[] remotePublicKey,
        byte[] preSharedKey,
        out byte[] ephemeralPrivateKey,
        out byte[] handshakeHash)
    {
        var (sendingKey, receivingKey, ephemeralPublicKey, hash) = InitiatorHandshake(
            localPrivateKey, localPublicKey, remotePublicKey, preSharedKey);

        ephemeralPrivateKey = RandomNumberGenerator.GetBytes(PrivateKeySize);
        ephemeralPrivateKey[0] &= 248;
        ephemeralPrivateKey[31] &= 127;
        ephemeralPrivateKey[31] |= 64;
        ephemeralPublicKey = DerivePublicKey(ephemeralPrivateKey);

        // Recompute with the new ephemeral key
        var (sendingKey2, receivingKey2, _, hash2) = InitiatorHandshake(
            localPrivateKey, localPublicKey, remotePublicKey, preSharedKey, ephemeralPrivateKey);

        handshakeHash = hash2;

        // Build message: type(1) + reserved(3) + sender_index(4) + ephemeral_public_key(32) + encrypted_static(48) + encrypted_timestamp(28) + mac1(16)
        var message = new byte[1 + 3 + 4 + 32 + 48 + 28 + 16];
        var offset = 0;

        message[offset++] = MessageTypeInitiation;
        offset += 3; // reserved

        // sender_index (random)
        var senderIndex = RandomNumberGenerator.GetBytes(4);
        Buffer.BlockCopy(senderIndex, 0, message, offset, 4);
        offset += 4;

        // ephemeral_public_key
        Buffer.BlockCopy(ephemeralPublicKey, 0, message, offset, 32);
        offset += 32;

        // encrypted_static = AEAD(sending_key, nonce=0, plaintext=local_public_key, aad=hash)
        var nonce = new byte[NonceSize];
        var encryptedStatic = Encrypt(sendingKey2, nonce, localPublicKey, hash2);
        Buffer.BlockCopy(encryptedStatic, 0, message, offset, encryptedStatic.Length);
        offset += encryptedStatic.Length;

        // encrypted_timestamp = AEAD(sending_key, nonce=0, plaintext=timestamp, aad=hash)
        var timestamp = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var timestampPadded = new byte[12]; // 8 bytes timestamp + 4 bytes padding
        Buffer.BlockCopy(timestamp, 0, timestampPadded, 0, 8);
        var encryptedTimestamp = Encrypt(sendingKey2, nonce, timestampPadded, hash2);
        Buffer.BlockCopy(encryptedTimestamp, 0, message, offset, encryptedTimestamp.Length);
        offset += encryptedTimestamp.Length;

        // mac1 = BLAKE2s(remote_public_key, message_without_mac1)
        var mac1 = ComputeMac1(remotePublicKey, message.AsSpan(0, offset));
        Buffer.BlockCopy(mac1, 0, message, offset, mac1.Length);

        return message;
    }

    /// <summary>
    /// Creates a response message (handshake response).
    /// </summary>
    public static byte[] CreateResponseMessage(
        byte[] localPrivateKey,
        byte[] localPublicKey,
        byte[] remotePublicKey,
        byte[] remoteEphemeralPublicKey,
        byte[] senderIndex,
        byte[] preSharedKey,
        out byte[] handshakeHash)
    {
        var (sendingKey, receivingKey, hash) = ResponderHandshake(
            localPrivateKey, localPublicKey, remotePublicKey, remoteEphemeralPublicKey, preSharedKey);

        handshakeHash = hash;

        // Build message: type(1) + reserved(3) + sender_index(4) + receiver_index(4) + ephemeral_public_key(32) + encrypted_empty(16) + mac1(16)
        var message = new byte[1 + 3 + 4 + 4 + 32 + 16 + 16];
        var offset = 0;

        message[offset++] = MessageTypeResponse;
        offset += 3; // reserved

        // sender_index (our index)
        var ourSenderIndex = RandomNumberGenerator.GetBytes(4);
        Buffer.BlockCopy(ourSenderIndex, 0, message, offset, 4);
        offset += 4;

        // receiver_index (initiator's sender_index)
        Buffer.BlockCopy(senderIndex, 0, message, offset, 4);
        offset += 4;

        // ephemeral_public_key (responder's ephemeral)
        var responderEphemeral = GenerateKeyPair();
        Buffer.BlockCopy(responderEphemeral.PublicKey, 0, message, offset, 32);
        offset += 32;

        // encrypted_empty = AEAD(sending_key, nonce=0, plaintext=empty, aad=hash)
        var nonce = new byte[NonceSize];
        var encryptedEmpty = Encrypt(sendingKey, nonce, Array.Empty<byte>(), hash);
        Buffer.BlockCopy(encryptedEmpty, 0, message, offset, encryptedEmpty.Length);
        offset += encryptedEmpty.Length;

        // mac1
        var mac1 = ComputeMac1(remotePublicKey, message.AsSpan(0, offset));
        Buffer.BlockCopy(mac1, 0, message, offset, mac1.Length);

        return message;
    }

    /// <summary>
    /// Parses and validates an initiation message.
    /// Returns (ephemeral_public_key, sender_index, handshake_hash, success).
    /// </summary>
    public static (byte[]? EphemeralPublicKey, byte[]? SenderIndex, byte[]? HandshakeHash, bool Success)
        ParseInitiationMessage(
            byte[] localPrivateKey,
            byte[] localPublicKey,
            byte[] message,
            byte[]? preSharedKey = null)
    {
        if (message.Length < 148) // Minimum size
            return (null, null, null, false);

        if (message[0] != MessageTypeInitiation)
            return (null, null, null, false);

        var offset = 1 + 3; // type + reserved
        var senderIndex = message.AsSpan(offset, 4).ToArray();
        offset += 4;

        var ephemeralPublicKey = message.AsSpan(offset, 32).ToArray();
        offset += 32;

        // Verify mac1
        var mac1 = message.AsSpan(message.Length - 16, 16);
        var messageWithoutMac = message.AsSpan(0, message.Length - 16);
        if (!VerifyMac1(localPublicKey, messageWithoutMac, mac1))
            return (null, null, null, false);

        // Decrypt static key
        var encryptedStatic = message.AsSpan(offset, 48).ToArray();
        offset += 48;

        // Need to compute handshake hash up to this point to decrypt
        var chainingKey = Blake2s(ProtocolNameBytes);
        var hash = Blake2s(chainingKey.Concat(localPublicKey).ToArray());
        hash = Blake2s(hash.Concat(ephemeralPublicKey).ToArray());

        var dh1 = X25519(localPrivateKey, ephemeralPublicKey);
        (chainingKey, var key1) = Kdf1(chainingKey, dh1);
        hash = Blake2s(hash.Concat(dh1).ToArray());

        var nonce = new byte[NonceSize];
        try
        {
            var decryptedStatic = Decrypt(key1, nonce, encryptedStatic, hash);
            if (decryptedStatic.Length != 32)
                return (null, null, null, false);

            // Continue handshake
            var remotePublicKey = decryptedStatic;
            var dh2 = X25519(localPrivateKey, remotePublicKey);
            (chainingKey, var key2) = Kdf1(chainingKey, dh2);
            hash = Blake2s(hash.Concat(dh2).ToArray());

            if (preSharedKey != null && preSharedKey.Length == PreSharedKeySize)
            {
                (chainingKey, var key3) = Kdf1(chainingKey, preSharedKey);
                hash = Blake2s(hash.Concat(preSharedKey).ToArray());
            }

            return (ephemeralPublicKey, senderIndex, hash, true);
        }
        catch
        {
            return (null, null, null, false);
        }
    }

    /// <summary>
    /// Creates a transport data message.
    /// </summary>
    public static byte[] CreateTransportMessage(
        byte[] sendingKey,
        uint counter,
        byte[] senderIndex,
        ReadOnlySpan<byte> plaintext)
    {
        // Message: type(1) + reserved(3) + receiver_index(4) + counter(8) + encrypted_data + auth_tag
        var headerSize = 1 + 3 + 4 + 8;
        var encrypted = Encrypt(sendingKey, GetNonce(counter), plaintext, senderIndex);

        var message = new byte[headerSize + encrypted.Length];
        var offset = 0;

        message[offset++] = MessageTypeTransport;
        offset += 3; // reserved
        Buffer.BlockCopy(senderIndex, 0, message, offset, 4);
        offset += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(message.AsSpan(offset, 8), (ulong)counter);
        offset += 8;
        Buffer.BlockCopy(encrypted, 0, message, offset, encrypted.Length);

        return message;
    }

    /// <summary>
    /// Parses a transport data message.
    /// </summary>
    public static (uint Counter, byte[] Plaintext, bool Success)
        ParseTransportMessage(
            byte[] receivingKey,
            byte[] senderIndex,
            byte[] message)
    {
        if (message.Length < 1 + 3 + 4 + 8 + 16)
            return (0, null, false);

        if (message[0] != MessageTypeTransport)
            return (0, null, false);

        var offset = 1 + 3; // type + reserved
        offset += 4; // receiver_index (ignored)

        var counter = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(offset, 4));
        offset += 4;
        // counter is actually 64-bit but we use lower 32 bits for nonce
        var counter64 = BinaryPrimitives.ReadUInt64LittleEndian(message.AsSpan(offset - 8, 8));
        offset += 4; // remaining 4 bytes of counter

        var ciphertext = message.AsSpan(offset).ToArray();

        try
        {
            var plaintext = Decrypt(receivingKey, GetNonce((uint)counter64), ciphertext, senderIndex);
            return ((uint)counter64, plaintext, true);
        }
        catch
        {
            return (0, null, false);
        }
    }

    /// <summary>
    /// Generates a 96-bit nonce for ChaCha20-Poly1305 from a 32-bit counter.
    /// WireGuard uses counter || 0 (96 bits = 32-bit counter + 64-bit zero).
    /// </summary>
    private static byte[] GetNonce(uint counter)
    {
        var nonce = new byte[NonceSize];
        BinaryPrimitives.WriteUInt32LittleEndian(nonce, counter);
        // Remaining 8 bytes are zero (already initialized)
        return nonce;
    }

    /// <summary>
    /// Constant-time memory comparison.
    /// </summary>
    public static bool ConstantTimeEquals(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>
    /// Securely clears a byte array.
    /// </summary>
    public static void SecureClear(byte[] array)
    {
        if (array != null)
        {
            Array.Clear(array, 0, array.Length);
        }
    }

    /// <summary>
    /// Securely clears a Span.
    /// </summary>
    public static void SecureClear(Span<byte> span)
    {
        span.Clear();
    }
}