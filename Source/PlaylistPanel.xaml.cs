using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace Nightwave;

internal sealed record PlaylistLine(PlaylistRow Track, string Heading)
{
    public bool HasPrompt => !string.IsNullOrWhiteSpace(Track.Prompt);
    public bool Ready => Track.Status == "Ready";
    public string Duration => Track.Length > 0 ? $"{Track.Length / 60}:{Track.Length % 60:00}" : "";
    public string Detail => Track.Id == null ? $"{Track.Status}   /   {Track.Genre}   /   {Track.Bpm} BPM" :
        Track.Genre + (Track.Bpm > 0 ? $"   /   {Track.Bpm} BPM" : "") +
        (Ready ? "" : "   /   " + (Track.Status == "Off" ? "Downloads off" : Track.Status));
    public string Tip => Ready ? "Download " + Track.Title + " as MP3" : Track.Status;
}

public partial class PlaylistPanel : UserControl
{
    PlaylistRow[]? shown;
    public PlaylistPanel() => InitializeComponent();

    Radio? source;

    internal void Refresh(Radio station)
    {
        source = station;
        Empty.Text = station.Running ? station.QueueStatus : "Press Play to start the playlist.";
        var rows = station.Playlist();
        if (ReferenceEquals(shown,rows)) return;
        shown = rows;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Rows.ItemsSource = rows.Select((item, i) => new PlaylistLine(item,
            i == 0 || rows[i - 1].Section != item.Section ? item.Section : "")).ToArray();
    }

    async void Download(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id } && source != null) await Save(Window.GetWindow(this), source, id);
    }

    internal static async Task Save(Window owner, Radio station, Guid id)
    {
        var set=station.SavedSet(id);
        await using var stream=set?.Stream;
        var file = stream==null ? await station.Download(id,CancellationToken.None) : null;
        if (stream==null && file?.Audio==null)
        {
            MessageBox.Show(owner, "This track is no longer available.", "Nightwave");
            return;
        }
        // Hold the selected recording across a song change. Long sets stream directly from disk.
        var dialog = new SaveFileDialog
        {
            Title = "Download song", Filter = "MP3 audio (*.mp3)|*.mp3", DefaultExt = ".mp3",
            FileName = set?.Name ?? file!.Name, OverwritePrompt = true, AddExtension = true
        };
        try
        {
            if (dialog.ShowDialog(owner)!=true) return;
            if(stream==null) await System.IO.File.WriteAllBytesAsync(dialog.FileName,file!.Audio!);
            else
            {
                await using var output=System.IO.File.Create(dialog.FileName);
                await stream.CopyToAsync(output);
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(owner, "Could not save the song.\n\n" + error.Message, "Nightwave");
        }
    }

}
