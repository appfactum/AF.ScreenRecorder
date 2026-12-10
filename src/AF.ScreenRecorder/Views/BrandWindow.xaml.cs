using System.IO;
using System.Windows;
using System.Windows.Media;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services;
using Microsoft.Win32;

namespace AF.ScreenRecorder.Views;

/// <summary>Edits the brand kit and inserts intro, outro, lower third and watermark into the project.</summary>
public partial class BrandWindow : Window
{
    /// <summary>The actions are carried out by the editor (they change the project).</summary>
    public interface IBrandActions
    {
        string InsertIntro(BrandKit kit);
        string InsertOutro(BrandKit kit);
        string InsertLowerThird(BrandKit kit);
        string AddWatermark(BrandKit kit);
        string ApplyBrandToTexts(BrandKit kit);
    }

    private readonly IBrandActions _actions;
    private BrandKit _kit;

    public BrandWindow(BrandKit kit, IBrandActions actions)
    {
        InitializeComponent();
        _kit = kit.Clone();
        _actions = actions;
        FontBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n).ToList();
        DataContext = _kit;
    }

    /// <summary>The edited kit.</summary>
    public BrandKit Kit => _kit;

    private void Run(Func<BrandKit, string> action)
    {
        try { StatusLine.Text = action(_kit); }
        catch (Exception ex) { StatusLine.Text = ex.Message; }
    }

    private void Intro_Click(object sender, RoutedEventArgs e) => Run(_actions.InsertIntro);
    private void Outro_Click(object sender, RoutedEventArgs e) => Run(_actions.InsertOutro);
    private void LowerThird_Click(object sender, RoutedEventArgs e) => Run(_actions.InsertLowerThird);
    private void Watermark_Click(object sender, RoutedEventArgs e) => Run(_actions.AddWatermark);
    private void ApplyTexts_Click(object sender, RoutedEventArgs e) => Run(_actions.ApplyBrandToTexts);

    private void BrowseLogo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = L.T("Pictures (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"), Title = L.T("Choose your logo") };
        if (dlg.ShowDialog(this) != true) return;
        _kit.LogoPath = dlg.FileName;
        DataContext = null;
        DataContext = _kit;
    }

    private void SaveKit_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = L.T("Brand kit (*.afbrand)|*.afbrand"), FileName = _kit.Name + ".afbrand" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(_kit, Project.JsonOptions));
        StatusLine.Text = L.T("Brand kit saved.");
    }

    private void LoadKit_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = L.T("Brand kit (*.afbrand)|*.afbrand") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _kit = System.Text.Json.JsonSerializer.Deserialize<BrandKit>(File.ReadAllText(dlg.FileName), Project.JsonOptions) ?? new BrandKit();
            DataContext = _kit;
            StatusLine.Text = L.F("Brand kit '{0}' loaded.", _kit.Name);
        }
        catch (Exception ex) { StatusLine.Text = L.T("The file could not be read: ") + ex.Message; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
