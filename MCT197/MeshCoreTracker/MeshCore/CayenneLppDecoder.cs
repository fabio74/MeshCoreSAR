using System.Buffers.Binary;
using MeshCoreTracker.Models;

namespace MeshCoreTracker.MeshCore;

public static class CayenneLppDecoder
{
    // Reserved by the custom T1000-E GPS5 firmware extension.
    private const byte GpsLatitudeFifthDecimalChannel = 250;
    private const byte GpsLongitudeFifthDecimalChannel = 251;

    private static readonly Dictionary<byte, int> Lengths = new()
    {
        [0x00] = 1,
        [0x01] = 1,
        [0x02] = 2,
        [0x03] = 2,
        [0x65] = 2,
        [0x66] = 1,
        [0x67] = 2,
        [0x68] = 1,
        [0x71] = 6,
        [0x73] = 2,
        [0x74] = 2,
        [0x86] = 6,
        [0x88] = 9,
    };

    public static TelemetryData Decode(ReadOnlySpan<byte> payload)
    {
        var result = new TelemetryData();
        var i = 0;

        while (i + 2 <= payload.Length)
        {
            var fieldStart = i;
            var channel = payload[i++];
            var type = payload[i++];

            if (!Lengths.TryGetValue(type, out var length))
            {
                var remainingHex = Convert.ToHexString(payload[fieldStart..]);
                result.Unknown.Add($"CH {channel:D3}: tipo LPP sconosciuto 0x{type:X2}; resto={remainingHex}");
                result.DecodeWarnings.Add($"Decodifica interrotta al byte {fieldStart}: tipo 0x{type:X2} non riconosciuto.");
                break;
            }

            if (i + length > payload.Length)
            {
                var remainingHex = Convert.ToHexString(payload[fieldStart..]);
                result.Unknown.Add($"CH {channel:D3}: campo 0x{type:X2} incompleto; dati={remainingHex}");
                result.DecodeWarnings.Add($"Campo LPP incompleto al byte {fieldStart}: attesi {length} byte, disponibili {payload.Length - i}.");
                break;
            }

            var raw = payload.Slice(i, length);
            i += length;
            var rawHex = Convert.ToHexString(raw);
            var description = DecodeField(result, channel, type, raw);
            result.DecodedFields.Add($"CH {channel:D3} | 0x{type:X2} | {description} | RAW={rawHex}");
        }

        if (i < payload.Length && payload.Length - i == 1)
        {
            result.DecodeWarnings.Add($"Byte finale isolato non decodificabile: 0x{payload[i]:X2}.");
        }

        // Missing or invalid extension channels intentionally leave the standard GPS intact.
        if (result.HasStandardGps &&
            result.IsGpsLatitudeCorrectionValid &&
            result.IsGpsLongitudeCorrectionValid &&
            result.GpsLatitudeCorrectionUnits.HasValue &&
            result.GpsLongitudeCorrectionUnits.HasValue)
        {
            result.Latitude = Math.Round(
                result.StandardLatitude!.Value + result.GpsLatitudeCorrectionUnits.Value * 0.00001,
                5, MidpointRounding.AwayFromZero);
            result.Longitude = Math.Round(
                result.StandardLongitude!.Value + result.GpsLongitudeCorrectionUnits.Value * 0.00001,
                5, MidpointRounding.AwayFromZero);
            result.HasGpsHighPrecision = true;
        }
        else
        {
            result.Latitude = result.StandardLatitude;
            result.Longitude = result.StandardLongitude;
        }

        return result;
    }

    private static string DecodeField(TelemetryData result, byte channel, byte type, ReadOnlySpan<byte> raw)
    {
        switch (type)
        {
            case 0x02:
            {
                var signedRaw = BinaryPrimitives.ReadInt16BigEndian(raw);
                var analogValue = signedRaw / 100.0;
                if (channel == GpsLatitudeFifthDecimalChannel)
                {
                    result.HasGpsLatitudeCorrectionChannel = true;
                    result.GpsLatitudeCorrectionRaw = signedRaw;
                    result.GpsLatitudeCorrectionUnits = analogValue;
                    result.IsGpsLatitudeCorrectionValid = IsGpsFifthDecimalCorrection(analogValue);
                    return $"GPS5 correzione latitudine={analogValue:0.##} (unità 1e-5°), raw signed={signedRaw}";
                }
                if (channel == GpsLongitudeFifthDecimalChannel)
                {
                    result.HasGpsLongitudeCorrectionChannel = true;
                    result.GpsLongitudeCorrectionRaw = signedRaw;
                    result.GpsLongitudeCorrectionUnits = analogValue;
                    result.IsGpsLongitudeCorrectionValid = IsGpsFifthDecimalCorrection(analogValue);
                    return $"GPS5 correzione longitudine={analogValue:0.##} (unità 1e-5°), raw signed={signedRaw}";
                }
                return $"Analog Input={analogValue:0.##}";
            }

            case 0x88:
            {
                var lat = ReadInt24BigEndian(raw[..3]) / 10000.0;
                var lon = ReadInt24BigEndian(raw.Slice(3, 3)) / 10000.0;
                var altitude = ReadInt24BigEndian(raw.Slice(6, 3)) / 100.0;
                result.StandardLatitude = lat;
                result.StandardLongitude = lon;
                result.Latitude = lat;
                result.Longitude = lon;
                result.AltitudeM = altitude;
                return $"GPS standard lat={lat:0.0000}, lon={lon:0.0000}, alt={altitude:0.00} m";
            }

            case 0x74:
                result.VoltageV = BinaryPrimitives.ReadUInt16BigEndian(raw) / 100.0;
                return $"Voltage={result.VoltageV:0.00} V";

            case 0x65:
                result.LuminosityLux = BinaryPrimitives.ReadUInt16BigEndian(raw);
                return $"Luminosity={result.LuminosityLux} lux";

            case 0x67:
            {
                var temperature = BinaryPrimitives.ReadInt16BigEndian(raw) / 10.0;
                result.TemperaturesC.Add(temperature);
                return $"Temperature={temperature:0.0} °C";
            }

            case 0x68:
                result.HumidityPercent = raw[0] / 2.0;
                return $"Humidity={result.HumidityPercent:0.0}%";

            case 0x73:
                result.BarometerHpa = BinaryPrimitives.ReadUInt16BigEndian(raw) / 10.0;
                return $"Barometer={result.BarometerHpa:0.0} hPa";

            case 0x00:
                return $"Digital Input={raw[0]}";
            case 0x01:
                return $"Digital Output={raw[0]}";
            case 0x03:
                return $"Analog Output={BinaryPrimitives.ReadInt16BigEndian(raw) / 100.0:0.##}";
            case 0x66:
                return $"Presence={raw[0]}";
            case 0x71:
                return $"Accelerometer RAW={Convert.ToHexString(raw)}";
            case 0x86:
                return $"Switch/contatore RAW={Convert.ToHexString(raw)}";
            default:
                return $"Tipo 0x{type:X2} RAW={Convert.ToHexString(raw)}";
        }
    }

    private static bool IsGpsFifthDecimalCorrection(double value) =>
        Math.Abs(value) <= 10.0 && Math.Abs(value - Math.Round(value)) < 0.000001;

    private static int ReadInt24BigEndian(ReadOnlySpan<byte> raw)
    {
        var value = (raw[0] << 16) | (raw[1] << 8) | raw[2];
        if ((value & 0x800000) != 0)
            value -= 1 << 24;
        return value;
    }
}
