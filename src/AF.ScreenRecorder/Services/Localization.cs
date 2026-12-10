using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace AF.ScreenRecorder;

/// <summary>
/// User interface language (English / German), switchable at runtime.
/// The English text is the key: <c>L.T("Delete")</c> returns "Löschen" in German.
/// German texts come from the embedded resource <c>Resources/Strings.de.json</c> (English → German);
/// a text that is missing there stays English.
/// </summary>
public sealed class L : INotifyPropertyChanged
{
    public static L Instance { get; } = new();

    public const string English = "en";
    public const string German = "de";

    private Dictionary<string, string> _german = new(StringComparer.Ordinal);
    private string _language = English;

    private L() { }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed (code that builds texts itself refreshes on it).</summary>
    public static event Action? LanguageChanged;

    /// <summary>"en" or "de".</summary>
    public string Language
    {
        get => _language;
        set
        {
            value = value == German ? German : English;
            if (_language == value) return;
            _language = value;
            if (value == German) EnsureGermanLoaded();
            var culture = new CultureInfo(value == German ? "de-DE" : "en-US");
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGerman)));
            LanguageChanged?.Invoke();
        }
    }

    public bool IsGerman => _language == German;

    /// <summary>The language used on first start: German for a German Windows, otherwise English.</summary>
    public static string DefaultLanguage =>
        CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == German ? German : English;

    /// <summary>Translates an English UI text.</summary>
    public static string T(string english)
    {
        var l = Instance;
        if (!l.IsGerman || string.IsNullOrEmpty(english)) return english;
        return l._german.TryGetValue(english, out var de) && !string.IsNullOrEmpty(de) ? de : english;
    }

    /// <summary>Translates an English format text ("{0} clips") and fills it in.</summary>
    public static string F(string englishFormat, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(englishFormat), args);

    /// <summary>Key names in shortcuts: "Ctrl+Shift+Del" → "Strg+Umschalt+Entf" in German.</summary>
    public static string Keys(string shortcut)
    {
        if (!Instance.IsGerman || string.IsNullOrEmpty(shortcut)) return shortcut;
        if (Instance._german.TryGetValue(shortcut, out var whole)) return whole;
        return System.Text.RegularExpressions.Regex.Replace(shortcut, "[A-Za-z][A-Za-z-]*", m => KeyName(m.Value));
    }

    private static string KeyName(string key) => key switch
    {
        "Ctrl" => "Strg",
        "Shift" => "Umschalt",
        "Del" => "Entf",
        "Delete" => "Entf",
        "Home" => "Pos1",
        "End" => "Ende",
        "Space" => "Leertaste",
        "Esc" => "Esc",
        "Enter" => "Eingabe",
        "Ins" => "Einfg",
        "PgUp" => "Bild↑",
        "PgDn" => "Bild↓",
        "Backspace" => "Rücktaste",
        "or" => "oder",
        "Mouse" => "Maus",
        "wheel" => "Rad",
        "click" => "Klick",
        "Double-click" => "Doppelklick",
        "Click" => "Klick",
        "drag" => "ziehen",
        _ => key,
    };

    private void EnsureGermanLoaded()
    {
        if (_german.Count > 0) return;
        try
        {
            using var stream = typeof(L).Assembly.GetManifestResourceStream("AF.ScreenRecorder.Resources.Strings.de.json");
            if (stream == null) return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            if (dict != null) _german = new Dictionary<string, string>(dict, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { /* stays English */ }
    }

    /// <summary>Converter behind {l:T}: ignores the bound value (the language) and translates the parameter.</summary>
    internal sealed class TextConverter : IValueConverter
    {
        public static readonly TextConverter Text = new(false);
        public static readonly TextConverter Shortcut = new(true);
        private readonly bool _keys;
        private TextConverter(bool keys) => _keys = keys;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            parameter is string s ? (_keys ? Keys(s) : T(s)) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}

/// <summary>
/// XAML: <c>Text="{l:T 'Delete the clip'}"</c> – the text follows the language switch immediately.
/// <c>{l:T 'Ctrl+D', Keys=True}</c> translates key names of a shortcut.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = "";

    /// <summary>Translate key names (for shortcuts) instead of looking the text up.</summary>
    public bool Keys { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var target = serviceProvider.GetService(typeof(IProvideValueTarget)) as IProvideValueTarget;
        // Dependency properties (also in styles and templates) get a live binding; anything else gets the current text.
        bool bindable = target?.TargetProperty is DependencyProperty
                        || target?.TargetObject is Setter
                        || target?.TargetObject?.GetType().FullName == "System.Windows.SharedDp";
        if (!bindable) return Keys ? L.Keys(Text) : L.T(Text);

        var binding = new Binding(nameof(L.Language))
        {
            Source = L.Instance,
            Mode = BindingMode.OneWay,
            Converter = Keys ? L.TextConverter.Shortcut : L.TextConverter.Text,
            ConverterParameter = Text,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
