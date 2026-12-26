using System.Globalization;
using Anata.Config;

namespace Anata.Gui.Config;

internal sealed class ConfigController
{
    private readonly List<ConfigField> _fields = [];
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _snapshots = new(StringComparer.Ordinal);

    public event EventHandler? DirtyChanged;

    public bool IsDirty
    {
        get
        {
            for (var i = 0; i < _fields.Count; i++)
            {
                var name = _fields[i].Name;
                if (!string.Equals(_values[name], _snapshots[name], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public void Register(ConfigField field)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (_values.TryAdd(field.Name, ""))
        {
            _snapshots[field.Name] = "";
            _fields.Add(field);
        }
    }

    public void Load(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        foreach (var field in _fields)
        {
            var value = ConfigFields.FormatValue(field.Property.GetValue(config));
            _values[field.Name] = value;
            _snapshots[field.Name] = value;
        }

        RaiseDirty();
    }

    public bool TryApplyTo(AppConfig config, out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(config);

        var parsed = new object?[_fields.Count];
        var problems = new List<string>();
        for (var index = 0; index < _fields.Count; index++)
        {
            var field = _fields[index];
            var text = _values[field.Name];
            if (!ConfigFields.TryParseValue(field.Property.PropertyType, text, out parsed[index]))
            {
                problems.Add(
                    $"{field.Label}: '{text}' is not a valid value for {field.Property.Name}."
                );
            }
        }

        if (problems.Count > 0)
        {
            errors = problems;
            return false;
        }

        for (var index = 0; index < _fields.Count; index++)
        {
            _fields[index].Property.SetValue(config, parsed[index]);
        }

        errors = [];
        return true;
    }

    public void MarkSaved()
    {
        foreach (var field in _fields)
        {
            _snapshots[field.Name] = _values[field.Name];
        }

        RaiseDirty();
    }

    public string GetValue(ConfigField field) => _values[field.Name];

    public bool GetBool(ConfigField field) =>
        bool.TryParse(_values[field.Name], out var result) && result;

    public int GetInt(ConfigField field, int fallback = 0) =>
        ConfigFields.TryParseInt(_values[field.Name], out var result) ? result : fallback;

    public bool SetInt(ConfigField field, int value) =>
        SetValue(field, value.ToString(CultureInfo.InvariantCulture));

    public (bool Dead, bool Live) GetBoolPair(ConfigField field)
    {
        var parts = SplitPair(field);
        var dead = parts.Length > 0 && bool.TryParse(parts[0], out var d) && d;
        var live = parts.Length > 1 && bool.TryParse(parts[1], out var l) && l;
        return (dead, live);
    }

    public bool SetBoolPair(ConfigField field, bool dead, bool live) =>
        SetValue(field, $"{(dead ? "true" : "false")},{(live ? "true" : "false")}");

    public (int Dead, int Live) GetIntPair(ConfigField field, int fallback = 0)
    {
        var parts = SplitPair(field);
        var first =
            parts.Length > 0 && ConfigFields.TryParseInt(parts[0], out var d) ? d : fallback;
        var second = parts.Length > 1 && ConfigFields.TryParseInt(parts[1], out var l) ? l : first;
        return (first, second);
    }

    public bool SetIntPair(ConfigField field, int dead, int live, bool emptyWhenZero = false) =>
        SetValue(
            field,
            emptyWhenZero && dead == 0 && live == 0
                ? ""
                : string.Create(CultureInfo.InvariantCulture, $"{dead},{live}")
        );

    public bool SetValue(ConfigField field, string text)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(text);

        if (!_values.TryGetValue(field.Name, out var current) || current == text)
        {
            return false;
        }

        var wasDirty = IsDirty;
        _values[field.Name] = text;
        if (wasDirty != IsDirty)
        {
            RaiseDirty();
        }
        return true;
    }

    private string[] SplitPair(ConfigField field) =>
        _values[field.Name]
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void RaiseDirty() => DirtyChanged?.Invoke(this, EventArgs.Empty);
}
