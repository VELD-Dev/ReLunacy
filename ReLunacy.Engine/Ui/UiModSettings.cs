using System.Globalization;

namespace ReLunacy.Engine.Ui;

/// <summary>
/// Made-up settings for the preview, one of each kind a mod can bind. The game asks the mod itself: LunaSDK's
/// Luna.GetConfig, Luna.StepConfig and Luna.SaveConfig.
/// </summary>
internal sealed class UiModSettings
{
    private sealed class Setting(string key, string description, double value, double? min = null, double? max = null, double step = 1, string[]? names = null, bool toggle = false)
    {
        public string Key => key;
        public string Description => description;
        public double Step => step;
        public string Type => toggle ? "bool" : names != null ? "enum" : step % 1 == 0 ? "int" : "float";
        public object Value => toggle ? value != 0 : value;
        public string Text => toggle ? value != 0 ? "true" : "false" : names != null ? names[(int)value] : value.ToString("0.######", CultureInfo.InvariantCulture);
        public object Min => names != null ? 0.0 : min ?? (object)AsUndefined.Value;
        public object Max => names != null ? names.Length - 1.0 : max ?? (object)AsUndefined.Value;

        public void Move(int steps)
        {
            if (toggle) value = steps % 2 == 0 ? value : 1 - value;
            else if (names != null) value = ((value + steps) % names.Length + names.Length) % names.Length;
            else value = Math.Clamp(Math.Round(value + steps * step, 6), min ?? double.MinValue, max ?? double.MaxValue);
        }
    }

    private readonly Setting[] _settings =
    [
        new("enabled", "Turns the mod on or off.", 1, toggle: true),
        new("difficulty", "How hard the enemies hit.", 1, names: ["Easy", "Normal", "Hard"]),
        new("walk_speed", "How fast Ratchet walks.", 1, 0.5, 3, 0.1),
        new("max_framerate", "Maximum framerate.", 60, 30, 120, 10),
        new("bolts_at_start", "Bolts to start a new game with. No limit.", 5000, step: 500),
    ];

    public int Count => _settings.Length;

    public void Send(As2Vm vm, object? clip, string guid)
    {
        foreach (var s in _settings) vm.CallMethodSafely(clip, "luna_addConfig", s.Key, s.Type, s.Value, s.Text, s.Description, s.Min, s.Max, s.Step);
        vm.CallMethodSafely(clip, "luna_endConfig", guid);
    }

    public void Move(As2Vm vm, object? clip, string key, int steps)
    {
        if (_settings.FirstOrDefault(s => s.Key == key) is not { } setting) return;
        setting.Move(steps);
        vm.CallMethodSafely(clip, "luna_setConfig", setting.Key, setting.Value, setting.Text);
    }
}
