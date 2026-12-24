using System.Windows;
using HkEngine.Core;

namespace HkEngine.Studio;

public partial class ProjectSettingsWindow : Window
{
    private readonly ProjectDocument _project;

    public ProjectSettingsWindow(ProjectDocument project, IEnumerable<string> mapNames)
    {
        InitializeComponent();
        _project = project;
        NameBox.Text = project.Name;
        AuthorBox.Text = project.Author;
        GenreBox.Text = project.Genre;
        VersionBox.Text = project.Version;
        foreach (var mapName in mapNames)
            StartMapBox.Items.Add(mapName);
        StartMapBox.SelectedItem = StartMapBox.Items.OfType<string>()
            .FirstOrDefault(m => string.Equals(m, project.StartMap, StringComparison.OrdinalIgnoreCase))
            ?? StartMapBox.Items.OfType<string>().FirstOrDefault();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(this, "El nombre del proyecto no puede estar vacío.", "Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _project.Name = name;
        _project.Author = AuthorBox.Text.Trim();
        _project.Genre = GenreBox.Text.Trim();
        _project.Version = string.IsNullOrWhiteSpace(VersionBox.Text) ? "1.0.0" : VersionBox.Text.Trim();
        if (StartMapBox.SelectedItem is string startMap)
            _project.StartMap = startMap;
        DialogResult = true;
    }
}
