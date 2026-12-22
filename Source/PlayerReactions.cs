using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Nightwave;

public partial class Player
{
    void SetReaction(long id, string emoji, bool active)
    {
        Station.Inbox.Chat.React(new(id,emoji,active),StudioChat.Desktop);
        RefreshChat();
    }

    void ToggleReaction(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: long id, DataContext: ReactionCount tap })
            SetReaction(id,tap.Emoji,!tap.Mine);
    }

    internal UniformGrid ReactionChoices(ChatLine line, Action? close = null)
    {
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(4) };
        foreach (var (emoji,label) in StudioChat.Emojis)
        {
            bool mine = line.Reactions?.Any(v => v.Emoji == emoji && v.Mine) == true;
            var button = new Button
            {
                Content = emoji, FontFamily = (FontFamily)FindResource("Emoji"), FontSize = 19,
                Width = 42, Height = 39, Padding = new Thickness(0), ToolTip = mine ? "Remove " + label : label,
                Background = (Brush)FindResource(mine ? "Off" : "Panel"),
                BorderBrush = (Brush)FindResource(mine ? "Mint" : "Panel")
            };
            AutomationProperties.SetName(button, (string)button.ToolTip);
            button.Click += (_,_) => { close?.Invoke(); SetReaction(line.Id,emoji,!mine); };
            grid.Children.Add(button);
        }
        return grid;
    }

    void ChooseReaction(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatLine line } anchor) return;
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false };
        var choices = ReactionChoices(line, () => popup.IsOpen = false);
        popup.Child = new Border
        {
            Background = (Brush)FindResource("Ink"), BorderBrush = (Brush)FindResource("Edge"),
            BorderThickness = new Thickness(1), Child = choices
        };
        KeyboardNavigation.SetTabNavigation(choices,KeyboardNavigationMode.Cycle);
        choices.PreviewKeyDown += (_,key) =>
        {
            if (key.Key != Key.Escape) return;
            key.Handled = true;
            popup.IsOpen = false;
            anchor.Focus();
        };
        popup.Opened += (_,_) => choices.Children[0].Focus();
        popup.IsOpen = true;
    }
}
