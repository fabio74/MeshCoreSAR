using System.Buffers.Binary;
using System.Text;
using MeshCoreTracker.Models;

namespace MeshCoreTracker.MeshCore;

public static class MeshCoreProtocol
{
    public const byte CmdAppStart = 0x01;
    public const byte CmdSendTextMessage = 0x02;
    public const byte CmdSendChannelTextMessage = 0x03;
    public const byte CmdGetContacts = 0x04;
    public const byte CmdSyncNextMessage = 0x0A;
    public const byte CmdSetDeviceTime = 0x06;
    public const byte CmdDeviceQuery = 0x16;
    public const byte CmdGetChannel = 0x1F;
    public const byte CmdSendTelemetryReq = 0x27;

    public const byte RespOk = 0x00;
    public const byte RespError = 0x01;
    public const byte RespContactsStart = 0x02;
    public const byte RespContact = 0x03;
    public const byte RespEndOfContacts = 0x04;
    public const byte RespSelfInfo = 0x05;
    public const byte RespContactMessage = 0x07;
    public const byte RespChannelMessage = 0x08;
    public const byte RespNoMoreMessages = 0x0A;
    public const byte RespContactMessageV3 = 0x10;
    public const byte RespChannelMessageV3 = 0x11;
    public const byte RespSent = 0x06;
    public const byte RespDeviceInfo = 0x0D;
    public const byte RespChannelInfo = 0x12;
    public const byte PushMessagesWaiting = 0x83;
    public const byte PushTelemetryResponse = 0x8B;

    public static byte[] BuildAppStart(string appName = "MeshCoreTracker", byte protocolVersion = 3)
    {
        var name = Encoding.UTF8.GetBytes(appName);
        var result = new byte[8 + name.Length];
        result[0] = CmdAppStart;
        result[1] = protocolVersion;
        // bytes 2..7 reserved = 0
        Buffer.BlockCopy(name, 0, result, 8, name.Length);
        return result;
    }

    public static byte[] BuildDeviceQuery(byte protocolVersion = 3) => [CmdDeviceQuery, protocolVersion];

    public static byte[] BuildSetDeviceTime(uint epochSeconds)
    {
        var result = new byte[5];
        result[0] = CmdSetDeviceTime;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(1), epochSeconds);
        return result;
    }

    public static byte[] BuildGetContacts() => [CmdGetContacts];


    public static byte[] BuildGetChannelInfo(byte channelIndex)
    {
        if (channelIndex > 7)
            throw new ArgumentOutOfRangeException(nameof(channelIndex), "Indice canale valido: 0..7.");

        return [CmdGetChannel, channelIndex];
    }

    public static byte[] BuildChannelTextMessage(
        byte channelIndex,
        string text,
        uint senderTimestamp,
        byte textType = 0)
    {
        if (channelIndex > 7)
            throw new ArgumentOutOfRangeException(nameof(channelIndex), "Indice canale valido: 0..7.");

        var messageBytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        if (messageBytes.Length == 0)
            throw new ArgumentException("Il messaggio non può essere vuoto.", nameof(text));
        if (messageBytes.Length > 160)
            throw new ArgumentException("Il payload testuale MeshCore non può superare 160 byte UTF-8.", nameof(text));

        // CMD_SEND_CHANNEL_TXT_MSG:
        // [0] code=3, [1] txt_type, [2] channel_idx,
        // [3..6] timestamp uint32 LE, [7..] UTF-8 text.
        var result = new byte[7 + messageBytes.Length];
        result[0] = CmdSendChannelTextMessage;
        result[1] = textType;
        result[2] = channelIndex;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(3, 4), senderTimestamp);
        Buffer.BlockCopy(messageBytes, 0, result, 7, messageBytes.Length);
        return result;
    }


    public static byte[] BuildSyncNextMessage() => [CmdSyncNextMessage];

    public static byte[] BuildDirectTextMessage(
        byte[] publicKeyPrefix,
        string text,
        uint senderTimestamp,
        byte attempt = 0,
        byte textType = 0)
    {
        if (publicKeyPrefix.Length != 6)
            throw new ArgumentException("Il prefisso public key deve essere di 6 byte.", nameof(publicKeyPrefix));

        var messageBytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        if (messageBytes.Length == 0)
            throw new ArgumentException("Il messaggio non può essere vuoto.", nameof(text));
        if (messageBytes.Length > 160)
            throw new ArgumentException("Il messaggio MeshCore non può superare 160 byte UTF-8.", nameof(text));
        if (attempt > 3)
            throw new ArgumentOutOfRangeException(nameof(attempt), "attempt deve essere compreso tra 0 e 3.");

        // CMD_SEND_TXT_MSG:
        // [0] code=2, [1] txt_type, [2] attempt, [3..6] timestamp LE,
        // [7..12] recipient public-key prefix (6 byte), [13..] UTF-8 text.
        var result = new byte[13 + messageBytes.Length];
        result[0] = CmdSendTextMessage;
        result[1] = textType;
        result[2] = attempt;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(3, 4), senderTimestamp);
        Buffer.BlockCopy(publicKeyPrefix, 0, result, 7, 6);
        Buffer.BlockCopy(messageBytes, 0, result, 13, messageBytes.Length);
        return result;
    }

    public static ContactTextMessage DecodeContactTextMessage(byte[] frame)
    {
        if (frame.Length == 0 ||
            (frame[0] != RespContactMessage && frame[0] != RespContactMessageV3))
            throw new InvalidDataException("Frame messaggio contatto non valido.");

        var offset = 1;
        double? snr = null;

        if (frame[0] == RespContactMessageV3)
        {
            if (frame.Length < 16)
                throw new InvalidDataException("Frame messaggio contatto V3 troppo corto.");
            snr = unchecked((sbyte)frame[1]) / 4.0;
            offset = 4; // SNR + 2 byte riservati
        }
        else if (frame.Length < 13)
        {
            throw new InvalidDataException("Frame messaggio contatto troppo corto.");
        }

        if (frame.Length < offset + 12)
            throw new InvalidDataException("Frame messaggio contatto incompleto.");

        var prefix = frame.AsSpan(offset, 6).ToArray();
        var pathLength = frame[offset + 6];
        var textType = frame[offset + 7];
        var senderTimestamp = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(offset + 8, 4));

        var textOffset = offset + 12;
        if (textType == 2)
        {
            if (frame.Length < textOffset + 4)
                throw new InvalidDataException("Firma messaggio incompleta.");
            textOffset += 4;
        }

        var text = textOffset < frame.Length
            ? Encoding.UTF8.GetString(frame.AsSpan(textOffset))
            : string.Empty;

        return new ContactTextMessage(
            prefix,
            pathLength,
            textType,
            senderTimestamp,
            text,
            snr);
    }


    public static ChannelInfo DecodeChannelInfo(byte[] frame)
    {
        if (frame.Length < 50 || frame[0] != RespChannelInfo)
            throw new InvalidDataException($"RESP_CODE_CHANNEL_INFO non valida ({frame.Length} byte).");

        var channelIndex = frame[1];
        var name = DecodeCString(frame.AsSpan(2, 32));
        var secret = frame.AsSpan(34, 16);

        var hasSecret = false;
        foreach (var b in secret)
        {
            if (b != 0)
            {
                hasSecret = true;
                break;
            }
        }

        var isPublic = channelIndex == 0;
        var isConfigured = isPublic || !string.IsNullOrWhiteSpace(name) || hasSecret;

        if (string.IsNullOrWhiteSpace(name))
            name = isPublic ? "Public" : $"Canale {channelIndex}";

        // Il secret non viene restituito al resto dell'app: serve solo per capire
        // se uno slot privato è configurato.
        return new ChannelInfo(channelIndex, name, isConfigured, isPublic);
    }

    public static ChannelTextMessage DecodeChannelTextMessage(byte[] frame)
    {
        if (frame.Length == 0 ||
            (frame[0] != RespChannelMessage && frame[0] != RespChannelMessageV3))
            throw new InvalidDataException("Frame messaggio canale non valido.");

        var offset = 1;
        double? snr = null;

        if (frame[0] == RespChannelMessageV3)
        {
            if (frame.Length < 11)
                throw new InvalidDataException("Frame messaggio canale V3 troppo corto.");

            snr = unchecked((sbyte)frame[1]) / 4.0;
            offset = 4; // SNR + 2 byte riservati
        }
        else if (frame.Length < 8)
        {
            throw new InvalidDataException("Frame messaggio canale troppo corto.");
        }

        var channelIndex = frame[offset];
        var pathLength = frame[offset + 1];
        var textType = frame[offset + 2];
        var senderTimestamp = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(offset + 3, 4));
        var textOffset = offset + 7;

        var text = textOffset < frame.Length
            ? Encoding.UTF8.GetString(frame.AsSpan(textOffset))
            : string.Empty;

        return new ChannelTextMessage(
            channelIndex,
            pathLength,
            textType,
            senderTimestamp,
            text,
            snr);
    }

    public static DeviceInfo DecodeDeviceInfo(byte[] frame)
    {
        if (frame.Length < 2 || frame[0] != RespDeviceInfo)
            throw new InvalidDataException("RESP_CODE_DEVICE_INFO non valida.");

        var firmwareVersion = frame[1];
        var maxChannels = 8;

        // Protocollo v3+: byte 3 = Max Channels.
        if (firmwareVersion >= 3 && frame.Length >= 4 && frame[3] > 0)
            maxChannels = Math.Clamp(frame[3], (byte)1, (byte)8);

        return new DeviceInfo(firmwareVersion, maxChannels);
    }

    public static byte[] BuildTelemetryRequest(byte[] publicKey)
    {
        if (publicKey.Length != 32)
            throw new ArgumentException("La public key MeshCore deve essere di 32 byte.", nameof(publicKey));

        var result = new byte[36];
        result[0] = CmdSendTelemetryReq;
        // bytes 1..3 reserved = 0
        Buffer.BlockCopy(publicKey, 0, result, 4, 32);
        return result;
    }

    public static byte[] EncodeUsbFrame(byte[] payload)
    {
        if (payload.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(payload));

        var packet = new byte[payload.Length + 3];
        packet[0] = (byte)'<';
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(1, 2), (ushort)payload.Length);
        Buffer.BlockCopy(payload, 0, packet, 3, payload.Length);
        return packet;
    }

    public static SelfInfo DecodeSelfInfo(byte[] frame)
    {
        if (frame.Length < 58 || frame[0] != RespSelfInfo)
            throw new InvalidDataException($"RESP_CODE_SELF_INFO non valida ({frame.Length} byte)." );

        var publicKey = frame.AsSpan(4, 32).ToArray();
        var latRaw = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(36, 4));
        var lonRaw = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(40, 4));
        var name = frame.Length > 58 ? DecodeCString(frame.AsSpan(58)) : "Nodo USB";
        if (string.IsNullOrWhiteSpace(name))
            name = "Nodo USB";

        var lat = latRaw / 1_000_000.0;
        var lon = lonRaw / 1_000_000.0;
        var hasPosition = !(latRaw == 0 && lonRaw == 0) &&
                          lat is >= -90 and <= 90 &&
                          lon is >= -180 and <= 180;

        return new SelfInfo(
            publicKey,
            name,
            hasPosition ? lat : null,
            hasPosition ? lon : null);
    }

    public static MeshContact DecodeContact(byte[] frame)
    {
        if (frame.Length < 148 || frame[0] != RespContact)
            throw new InvalidDataException($"RESP_CODE_CONTACT non valida ({frame.Length} byte)." );

        var publicKey = frame.AsSpan(1, 32).ToArray();
        var advType = frame[33];
        var flags = frame[34];
        var outPathLength = unchecked((sbyte)frame[35]);
        var name = DecodeCString(frame.AsSpan(100, 32));
        var lastAdvert = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(132, 4));
        var latRaw = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(136, 4));
        var lonRaw = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(140, 4));
        var lastModified = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(144, 4));

        if (string.IsNullOrWhiteSpace(name))
            name = Convert.ToHexString(publicKey.AsSpan(0, 6)).ToLowerInvariant();

        return new MeshContact(
            publicKey,
            name,
            advType,
            flags,
            outPathLength,
            lastAdvert,
            latRaw == 0 ? null : latRaw / 1_000_000.0,
            lonRaw == 0 ? null : lonRaw / 1_000_000.0,
            lastModified);
    }

    public static SentResponse DecodeSentResponse(byte[] frame)
    {
        if (frame.Length < 10 || frame[0] != RespSent)
            throw new InvalidDataException("RESP_CODE_SENT non valida.");

        return new SentResponse(
            frame[1],
            frame.AsSpan(2, 4).ToArray(),
            BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(6, 4)));
    }

    public static TelemetryResponse DecodeTelemetryResponse(byte[] frame)
    {
        if (frame.Length < 8 || frame[0] != PushTelemetryResponse)
            throw new InvalidDataException("PUSH_CODE_TELEMETRY_RESPONSE non valida.");

        var prefix = frame.AsSpan(2, 6).ToArray();
        var lpp = frame.AsSpan(8).ToArray();
        return new TelemetryResponse(prefix, lpp, CayenneLppDecoder.Decode(lpp), frame.ToArray());
    }

    private static string DecodeCString(ReadOnlySpan<byte> bytes)
    {
        var zero = bytes.IndexOf((byte)0);
        if (zero >= 0)
            bytes = bytes[..zero];
        return Encoding.UTF8.GetString(bytes).Trim();
    }
}

public sealed record SelfInfo(byte[] PublicKey, string Name, double? Latitude, double? Longitude);
public sealed record SentResponse(byte SendType, byte[] ExpectedAckOrTag, uint SuggestedTimeoutMs);
public sealed record TelemetryResponse(byte[] PublicKeyPrefix, byte[] LppPayload, TelemetryData Decoded, byte[] RawFrame);
public sealed record ContactTextMessage(
    byte[] PublicKeyPrefix,
    byte PathLength,
    byte TextType,
    uint SenderTimestamp,
    string Text,
    double? Snr);

public sealed record ChannelInfo(
    byte ChannelIndex,
    string Name,
    bool IsConfigured,
    bool IsPublic);

public sealed record ChannelTextMessage(
    byte ChannelIndex,
    byte PathLength,
    byte TextType,
    uint SenderTimestamp,
    string Text,
    double? Snr);

public sealed record DeviceInfo(
    byte FirmwareVersion,
    int MaxChannels);

