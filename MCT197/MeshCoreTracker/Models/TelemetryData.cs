namespace MeshCoreTracker.Models;

public sealed class TelemetryData
{
    // Coordinates decoded from the standard CayenneLPP GPS item (0x88).
    public double? StandardLatitude { get; set; }
    public double? StandardLongitude { get; set; }

    // Final coordinates after applying the optional GPS5 correction channels.
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? AltitudeM { get; set; }

    // Raw Analog Input values received on the two private GPS5 channels.
    // The raw signed 16-bit value is CayenneLPP Analog Input scaled by 0.01.
    public bool HasGpsLatitudeCorrectionChannel { get; set; }
    public bool HasGpsLongitudeCorrectionChannel { get; set; }
    public short? GpsLatitudeCorrectionRaw { get; set; }
    public short? GpsLongitudeCorrectionRaw { get; set; }
    public double? GpsLatitudeCorrectionUnits { get; set; }
    public double? GpsLongitudeCorrectionUnits { get; set; }
    public bool IsGpsLatitudeCorrectionValid { get; set; }
    public bool IsGpsLongitudeCorrectionValid { get; set; }
    public bool HasGpsHighPrecision { get; set; }

    public double? VoltageV { get; set; }
    public int? LuminosityLux { get; set; }
    public List<double> TemperaturesC { get; } = [];
    public double? HumidityPercent { get; set; }
    public double? BarometerHpa { get; set; }

    // One human-readable line for every recognized CayenneLPP field.
    // Raw bytes are retained in each line for diagnostics.
    public List<string> DecodedFields { get; } = [];
    public List<string> Unknown { get; } = [];
    public List<string> DecodeWarnings { get; } = [];

    public bool HasGps => Latitude.HasValue && Longitude.HasValue;
    public bool HasStandardGps => StandardLatitude.HasValue && StandardLongitude.HasValue;
}
