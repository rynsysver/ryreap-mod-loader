using System.Globalization;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

public static class SettingValueValidator
{
    public static string? Validate(PackSettingDefinition definition, string? value)
    {
        value ??= string.Empty;
        switch (definition.Kind)
        {
            case PackSettingKind.Toggle:
                return bool.TryParse(value, out _) ? null : "Choose true or false.";
            case PackSettingKind.Number:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return "Enter a valid number.";
                if (definition.Minimum is double minimum && number < minimum) return $"Must be at least {minimum}.";
                if (definition.Maximum is double maximum && number > maximum) return $"Must be at most {maximum}.";
                return null;
            case PackSettingKind.Choice:
                return definition.Options.Any(option => string.Equals(option.Value, value, StringComparison.Ordinal)) ? null : "Choose one of the listed options.";
            case PackSettingKind.Keybind:
                return value.Length == 0 ? null : (value.Length <= 32 ? null : "Keybind name is too long.");
            case PackSettingKind.Text:
            default:
                return null;
        }
    }

    public static string GetDefault(PackSettingDefinition definition)
    {
        if (definition.DefaultValue is System.Text.Json.JsonElement element)
            return element.ValueKind switch
            {
                System.Text.Json.JsonValueKind.String => element.GetString() ?? string.Empty,
                System.Text.Json.JsonValueKind.True => bool.TrueString,
                System.Text.Json.JsonValueKind.False => bool.FalseString,
                System.Text.Json.JsonValueKind.Number => element.GetRawText(),
                _ => string.Empty
            };
        if (definition.DefaultBoolean is bool boolean) return boolean.ToString();
        if (definition.DefaultNumber is double number) return number.ToString(CultureInfo.InvariantCulture);
        return definition.DefaultText ?? definition.DefaultValue?.ToString() ?? string.Empty;
    }
}
