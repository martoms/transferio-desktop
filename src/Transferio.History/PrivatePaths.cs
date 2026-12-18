namespace Transferio.History;

/// <summary>Reference validation only. The UI must check permissions, reparse points and real locality before use.</summary>
internal static class PrivatePaths
{
    private const int MaximumPathLength = 4096;

    internal static string? NormalizeOptional(string? value)
    {
        if (value is null) return null;
        if (value.Length is 0 or > MaximumPathLength || value.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(value))
            throw new ArgumentException("Choose a fully qualified local path.");
        if (OperatingSystem.IsWindows())
        {
            value = value.Replace('/', '\\');
            // Do not pass UNC, extended device or alternate data stream paths to native UI.
            if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' ||
                value[2] != '\\' || value.AsSpan(2).Contains(':'))
                throw new ArgumentException("Choose a drive-qualified path, without a device or stream.");
            foreach (var component in value[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries))
            {
                if (component is "." or ".." || component.Any(c => "<>\"|?*".Contains(c)) ||
                    component[^1] is '.' or ' ' || IsReservedWindowsName(component))
                    throw new ArgumentException("Choose a normal Windows path.");
            }
        }
        else if (value.StartsWith("//",StringComparison.Ordinal))
            throw new ArgumentException("Choose a fully qualified local path.");
        var full = Path.GetFullPath(value);
        if (full.Length > MaximumPathLength) throw new ArgumentException("The chosen path is too long.");
        return full;
    }

    internal static bool IsNormalizedOptional(string? value)
    {
        try { return string.Equals(NormalizeOptional(value),value,StringComparison.Ordinal); }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static bool IsReservedWindowsName(string part)
    {
        var key = part.Split('.',2)[0].TrimEnd().ToUpperInvariant();
        return key is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
               key.Length==4 && (key.StartsWith("COM",StringComparison.Ordinal) || key.StartsWith("LPT",StringComparison.Ordinal)) &&
               "123456789¹²³".Contains(key[3]);
    }
}
