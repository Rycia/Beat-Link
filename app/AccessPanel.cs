using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace BeatBridge;

public partial class ConsoleView
{
    Window? historyWindow;
    bool reviewing;
    Invitation? pendingInvite;
    void EnableClick(object s, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Register this copy of Beat Link for beatlink:// links in your Windows account? You can also paste links without registering.", "Enable invitation links", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { Invitation.Register(); MessageBox.Show(this, "This copy will open Beat Link invites. Enable links again if you move or update it."); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    void MakeClick(object s, RoutedEventArgs e)
    {
        if (link == null || ticket.Length == 0) return;
        try
        {
            Clipboard.SetText(link.Invitations.Issue(ticket.Split('#')[0], sender));
            MessageBox.Show(this, "Private invite link copied. Expires in 10 minutes. A new link replaces the previous link. Verify the recipient’s device ID before approving.");
        }
        catch { MessageBox.Show(this, "Clipboard unavailable. Copy a new invite."); }
    }
    void PasteClick(object s, RoutedEventArgs e)
    {
        try { Review(Clipboard.GetText().Trim()); } catch { MessageBox.Show(this, "Clipboard unavailable."); }
    }
    internal void Review(string text)
    {
        if (shutdown != null || reviewing) { Info.Text = "Finish the current session before opening another invitation."; return; }
        reviewing = true;
        try
        {
            var offer = Invitation.Parse(text);
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Direction.SelectedIndex = offer.Send ? 0 : 1;
            Side.SelectedIndex = 1;
            LocationBox.Text = offer.Address;
            pendingInvite = offer;
            Info.Text = "Invite from " + offer.Address + " · Choose your device and click Connect to review.";
            if (EndpointList.SelectedItem != null && (MidiPanel.Visibility != Visibility.Visible || MidiDevices.SelectedItem != null))
                PowerClick(Power, new RoutedEventArgs());
        }
        catch { MessageBox.Show(this, "Invalid Beat Link invite. Ask for a new link."); }
        finally { reviewing = false; }
    }

    void HistoryClick(object sender, RoutedEventArgs args)
    {
        if (historyWindow != null) { historyWindow.Activate(); return; }
        var panel = new StackPanel { Margin = new Thickness(16) };
        var window = new Window
        {
            Title = "Beat Link  ·  Connection history",
            Owner = this,
            Width = 800,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel }
        };
        historyWindow = window;
        var guard = settings.Access;
        var bans = new ListView { Height = 105, DisplayMemberPath = "Label" };
        var records = new ListView { Height = 290, DisplayMemberPath = "Label" };
        var lift = new Button { Content = "Lift selected ban", Padding = new Thickness(10, 5, 10, 5) };
        var clear = new Button { Content = "Clear history", Padding = new Thickness(10, 5, 10, 5) };
        panel.Children.Add(new TextBlock { Text = "Active IP bans", FontSize = 19, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Five authentication failures in five minutes trigger a 15-minute ban. Times are local.", Margin = new Thickness(0, 5, 0, 7) });
        panel.Children.Add(bans); panel.Children.Add(lift);
        panel.Children.Add(new TextBlock { Text = "Recent connections   /   Last 200 events", FontSize = 19, Margin = new Thickness(0, 12, 0, 6) });
        panel.Children.Add(records); panel.Children.Add(clear);
        AccessState? last = null;
        void RefreshRows()
        {
            var state = guard.Snapshot();
            if (last == null || !state.Events.SequenceEqual(last.Events)) records.ItemsSource = state.Events;
            if (last == null || !state.Bans.SequenceEqual(last.Bans)) bans.ItemsSource = state.Bans;
            last = state;
        }
        lift.Click += delegate { if (bans.SelectedItem is BanRow row) { guard.Lift(row.Peer); Persist(); RefreshRows(); } };
        clear.Click += delegate { guard.Clear(); Persist(); RefreshRows(); };
        var poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        poll.Tick += delegate { RefreshRows(); };
        window.Closed += delegate { poll.Stop(); historyWindow = null; };
        RefreshRows(); poll.Start(); window.Show();
    }
}
