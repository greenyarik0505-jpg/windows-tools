namespace WindowsTools.ThermalHelper;

/// <summary>Converts raw Windows WMI thermal values into validated degrees Celsius.</summary>
public static class ThermalTemperatureConverter
{
    internal const double MinValidCelsius = -20.0;
    internal const double MaxValidCelsius = 150.0;

    /// <summary>Converts ACPI thermal zone readings reported in tenths of Kelvin.</summary>
    public static bool TryKelvinTenthsToCelsius(uint tenthsKelvin, out double celsius)
    {
        if (tenthsKelvin == 0)
        {
            celsius = 0;
            return false;
        }

        return TryClampCelsius((tenthsKelvin / 10.0) - 273.15, out celsius);
    }

    /// <summary>Converts performance counter thermal zone readings reported in Kelvin (or °C).</summary>
    public static bool TryKelvinOrCelsiusToCelsius(double rawValue, out double celsius)
    {
        if (double.IsNaN(rawValue) || double.IsInfinity(rawValue) || rawValue <= 0)
        {
            celsius = 0;
            return false;
        }

        var converted = rawValue > 180.0 ? rawValue - 273.15 : rawValue;
        return TryClampCelsius(converted, out celsius);
    }

    /// <summary>Converts boxed numeric or string WMI sensor values into a <see cref="double"/>.</summary>
    public static bool TryExtractNumericValue(object? rawValue, out double result)
    {
        switch (rawValue)
        {
            case byte b: result = b; return true;
            case sbyte sb: result = sb; return true;
            case short s: result = s; return true;
            case ushort us: result = us; return true;
            case int i: result = i; return true;
            case uint ui: result = ui; return true;
            case long l: result = l; return true;
            case ulong ul: result = ul; return true;
            case float f: result = f; return true;
            case double d: result = d; return true;
            case decimal m: result = (double)m; return true;
            case string text:
                return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result);
            default:
                result = 0;
                return false;
        }
    }

    /// <summary>Converts storage reliability temperature values reported in whole degrees Celsius.</summary>
    public static bool TryStorageTempToCelsius(object? rawValue, out double celsius)
    {
        if (!TryExtractNumericValue(rawValue, out var value) || value <= 0)
        {
            celsius = 0;
            return false;
        }

        return TryClampCelsius(value, out celsius);
    }

    private static bool TryClampCelsius(double candidate, out double celsius)
    {
        if (candidate < MinValidCelsius || candidate > MaxValidCelsius)
        {
            celsius = 0;
            return false;
        }

        celsius = Math.Round(candidate, 1);
        return true;
    }
}
