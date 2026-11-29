using System.Globalization;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.ViewModels;

public sealed class SettingViewModel : ObservableObject
{
    private readonly PackSettingDefinition _definition;
    private readonly Action<string, string> _saveValue;
    private string _value;
    private string? _error;

    public SettingViewModel(PackSettingDefinition definition, string? storedValue, Action<string, string> saveValue)
    {
        _definition = definition;
        _saveValue = saveValue;
        _value = storedValue ?? SettingValueValidator.GetDefault(definition);
        ValidateAndSave();
    }

    public string Id => _definition.Id;
    public string Label => string.IsNullOrWhiteSpace(_definition.Label) ? _definition.Id : _definition.Label;
    public string? Description => _definition.Description;
    public PackSettingKind Kind => _definition.Kind;
    public double Minimum => _definition.Minimum ?? 0;
    public double Maximum => _definition.Maximum ?? 100;
    public double Step => _definition.Step ?? 1;
    public double NumberValue
    {
        get => double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : Minimum;
        set
        {
            // Snap to the step and round off floating-point noise (e.g. 1.2000000000000002 -> 1.2).
            var snapped = Step > 0 ? Math.Round((value - Minimum) / Step) * Step + Minimum : value;
            snapped = Math.Round(Math.Clamp(snapped, Minimum, Maximum), 6);
            Value = snapped.ToString(CultureInfo.InvariantCulture);
        }
    }

    private bool _hasKeybindConflict;
    public bool HasKeybindConflict { get => _hasKeybindConflict; set => SetProperty(ref _hasKeybindConflict, value); }
    public bool BooleanValue
    {
        get => bool.TryParse(Value, out var result) && result;
        set => Value = value.ToString();
    }
    public IReadOnlyList<PackSettingOption> Options => _definition.Options;

    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(NumberValue));
            OnPropertyChanged(nameof(BooleanValue));
            ValidateAndSave();
        }
    }

    public string? Error { get => _error; private set => SetProperty(ref _error, value); }

    public void Reset()
    {
        Value = SettingValueValidator.GetDefault(_definition);
    }

    private void ValidateAndSave()
    {
        Error = SettingValueValidator.Validate(_definition, _value);
        if (Error is null) _saveValue(Id, _value);
    }
}
