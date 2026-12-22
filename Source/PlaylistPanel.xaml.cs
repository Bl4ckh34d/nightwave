using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nightwave;

internal sealed record PlaylistLine(PlaylistRow Track, string Heading)
{
    public bool Ready => Track.Status == "Ready";
    public string Duration => Track.Length > 0 ? $"{Track.Length / 60}:{Track.Length % 60:00}" : "";
    public string Detail => $"{Track.Genre}   /   {Track.Bpm} BPM" + (Ready ? "" : "   /   " + Track.Status);
    public string Tip => Ready ? "Download " + Track.Title + " as MP3" : Track.Status;
}

public partial class PlaylistPanel : UserControl
{
    PlaylistRow[]? shown;
    public PlaylistPanel() => InitializeComponent();

    Player Player => (Player)Window.GetWindow(this);

    internal void Refresh(Radio station)
    {
        var rows = station.Bus.Playlist(station.Upcoming);
        if (shown != null && rows.SequenceEqual(shown)) return;
        shown = rows;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Rows.ItemsSource = rows.Select((item, i) => new PlaylistLine(item,
            i == 0 || rows[i - 1].Section != item.Section ? item.Section : "")).ToArray();
    }

    async void Download(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id }) await Save(Player, Player.Station.Bus, id);
    }

    internal static async Task Save(Window owner, Mixer bus, Guid id)
    {
        var file = bus.FindTrack(id);
        if (file?.Audio is not { } data)
        {
            MessageBox.Show(owner, "This track is no longer available.", "Nightwave");
            return;
        }
        // Hold the selected bytes while the dialog is open, even across a song change.
        var dialog = new SaveFileDialog
        {
            Title = "Download song", Filter = "MP3 audio (*.mp3)|*.mp3", DefaultExt = ".mp3",
            FileName = file.Name, OverwritePrompt = true, AddExtension = true
        };
        try
        {
            if (dialog.ShowDialog(owner) == true) await System.IO.File.WriteAllBytesAsync(dialog.FileName, data);
        }
        catch (Exception error)
        {
            MessageBox.Show(owner, "Could not save the song.\n\n" + error.Message, "Nightwave");
        }
    }

    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject target && !App.OnButton(target)) Player.DragMove();
    }

    void Dismiss(object sender, RoutedEventArgs e) => Player.TogglePlaylist(sender, e);
}
