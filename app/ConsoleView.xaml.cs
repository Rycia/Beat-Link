using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Security.Cryptography;

namespace BeatBridge;

public partial class ConsoleView : Window
{
    readonly Preferences settings;
    readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly string[] transport = ["Quick tunnel · testing", "Direct IP or DNS", "Reverse proxy · local listener"];
    readonly int[] delays = [15, 30, 60, 120, 240];
    Session? link;
    CancellationTokenSource? shutdown;
    string ticket = "";
    bool quitting, sender, hosting;

    public ConsoleView() : this(Preferences.Load()) { }
    internal ConsoleView(Preferences model)
    {
        InitializeComponent();
        LocationBox.TextChanged += delegate { pendingInvite = null; };
        settings = model;
        Trust.IsChecked = settings.TrustProxy;
        Build.Text = $"48 kHz   /   Stereo      •      {GetType().Assembly.GetName().Version!.ToString(3)}";
        foreach (var n in Enumerable.Range(1, 4))
            Steps.Children.Add(new Label { Content = n, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(6), Margin = new Thickness(3) });
        Direction.ItemsSource = new[] { "DJ   ·   Send audio and tempo", "VJ   ·   Receive audio and drive Link" };
        Direction.SelectedIndex = settings.Role;
        Method.ItemsSource = transport;
        Method.SelectedIndex = settings.Mode;
        Side.ItemsSource = new[] { "Host · accept incoming", "Join · use invitation" };
        Tcp.Text = settings.Port;
        Offset.Text = settings.Trim;
        OscNumber.Text = settings.OscPort;
        Timing.SelectionChanged += delegate { TimingInstructions(); };
        EncodingChoice.ItemsSource = new[] { "Uncompressed float PCM", "Low-delay Opus 320 kbps" };
        EncodingChoice.SelectedIndex = settings.Quality;
        Configure();
        Direction.SelectionChanged += delegate { Capture(); Configure(); };
        Method.SelectionChanged += delegate { Instructions(); };
        Side.SelectionChanged += delegate
        {
            if (hosting) settings.Host = LocationBox.Text;
            else if (!LocationBox.Text.Contains("#i:")) settings.Join = LocationBox.Text;
            SelectSide();
        };
        EndpointList.SelectionChanged += delegate
        {
            if (link != null && EndpointList.SelectedItem is Route device) link.Routing = device;
        };
        refresh.Tick += delegate { RenderState(); };
        RenderState();
        Loaded += delegate { refresh.Start(); };
        Closing += (_, ev) =>
        {
            if (shutdown != null) { ev.Cancel = true; quitting = true; shutdown.Cancel(); }
            else { refresh.Stop(); Persist(); }
        };
    }
    void Capture()
    {
        settings.Role = Direction.SelectedIndex;
        settings.TrustProxy = Trust.IsChecked == true;
        settings.Trim = Offset.Text;
        settings.Port = Tcp.Text;
        settings.Quality = EncodingChoice.SelectedIndex;
        settings.OscPort = OscNumber.Text;
        if (MidiDevices.SelectedItem is string port) settings.MidiPort = port;
        if (Timing.SelectedItem is TempoProfile profile)
        {
            if (sender) settings.SourceProfile = profile.Name;
            else settings.DestinationProfile = profile.Name;
        }
        settings.Mode = Method.SelectedIndex;
        settings.VjHosts = hosting != sender;
        if (hosting) settings.Host = LocationBox.Text;
        else if (pendingInvite == null && !LocationBox.Text.Contains("#i:") && !LocationBox.Text.StartsWith("beatlink:", StringComparison.OrdinalIgnoreCase)) settings.Join = LocationBox.Text;
        var chosen = (EndpointList.SelectedItem as Route)?.Key;
        if (sender)
        {
            settings.Input = chosen ?? settings.Input;
        }
        else
        {
            settings.Output = chosen ?? settings.Output;
            settings.Buffer = Primary.SelectedIndex;
        }
    }
    void Persist()
    {
        Capture();
        try { settings.Save(); } catch (Exception error) { MessageBox.Show(this, error.Message, "Unable to save settings"); }
    }
    void Configure()
    {
        sender = Direction.SelectedIndex == 0;
        TimingTitle.Content = sender ? "BPM source" : "BPM destination";
        var profiles = TempoProfile.Choices(sender);
        Timing.ItemsSource = profiles;
        string selected = sender ? settings.SourceProfile : settings.DestinationProfile;
        Timing.SelectedItem = profiles.FirstOrDefault(p => p.Name == selected) ?? profiles[0];
        PrimaryLabel.Content = "Receive buffer";
        Primary.IsEnabled = !sender;
        SecondaryLabel.Content = sender ? "Audio format" : "Link offset in ms (+ delays)";
        AudioLabel.Content = sender ? "One source  ·  Loopback includes all apps on that endpoint" : "Play the incoming mix on";
        Primary.ItemsSource = delays.Select(n => $"{n} ms").ToArray();
        Primary.SelectedIndex = settings.Buffer;
        EncodingChoice.Visibility = Ping.Visibility = sender ? Visibility.Visible : Visibility.Collapsed;
        Offset.Visibility = sender ? Visibility.Collapsed : Visibility.Visible;
        Side.SelectedIndex = sender != settings.VjHosts ? 0 : 1;
        SelectSide();
        Populate(sender ? settings.Input : settings.Output);
    }
    void TimingInstructions()
    {
        if (Timing.SelectedItem is not TempoProfile profile) return;
        TimingHelp.Text = profile.Help;
        MidiPanel.Visibility = Downbeat.Visibility = profile.Kind == TempoKind.Mixxx ? Visibility.Visible : Visibility.Collapsed;
        if (profile.Kind == TempoKind.Mixxx) ListMidi();
        OscBox.Visibility = profile.Kind == TempoKind.Osc ? Visibility.Visible : Visibility.Collapsed;
        Offset.IsEnabled = profile.Kind == TempoKind.Link;
    }
    void SelectSide()
    {
        hosting = Side.SelectedIndex == 0;
        Method.Visibility = Share.Visibility = ClearAccess.Visibility = hosting ? Visibility.Visible : Visibility.Collapsed;
        DestinationTitle.Content = hosting ? "Advertised IP, hostname or wss:// address" : "Paste the complete private invitation";
        LocationBox.Text = hosting ? settings.Host : settings.Join;
        Instructions();
    }
    void Instructions()
    {
        Trust.Visibility = hosting && Method.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        MakeLink.Visibility = hosting ? Visibility.Visible : Visibility.Collapsed;
        Destination.Visibility = hosting && Method.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        Guide.Text = (hosting ? Method.SelectedIndex switch
        {
            0 => "Temporary Cloudflare tunnel. Copy the new private invite after each start.",
            1 => "Direct mode listens on all interfaces. Remote access may require a firewall rule and port forwarding.",
            _ => "Route your secure WebSocket address to /beat on the local port. Only loopback will listen."
        } : "Verify the device ID with your host.");
    }
    void Populate(string? id)
    {
        try
        {
            var routes = Route.Available(sender).ToArray();
            EndpointList.ItemsSource = routes;
            EndpointList.SelectedItem = routes.FirstOrDefault(d => d.Key == id);
        }
        catch (Exception ex) { Info.Text = ex.Message; }
    }
    void ListMidi()
    {
        var previous = MidiDevices.SelectedItem as string ?? settings.MidiPort;
        MidiDevices.ItemsSource = MixxxInput.Ports();
        MidiDevices.SelectedItem = previous;
        if (MidiDevices.Items.Count == 0) TimingHelp.Text = "Create a virtual MIDI port first, then rescan audio and enable MIDI for light in Mixxx.";
    }
    void ListAudio(object sender, RoutedEventArgs e)
    {
        Populate((EndpointList.SelectedItem as Route)?.Key);
        if (MidiPanel.IsVisible && link == null) TimingInstructions();
    }
    void Realign(object sender, RoutedEventArgs e) => link?.Grid?.NextBar();
    void RenderState()
    {
        bool idle = shutdown == null;
        Direction.IsEnabled = Config.IsEnabled = ClearAccess.IsEnabled = idle;
        Power.Content = idle ? (hosting ? "Start host" : "Connect") : "Stop";
        Power.IsEnabled = idle ? EndpointList.SelectedItem != null : !shutdown!.IsCancellationRequested;
        Ping.IsEnabled = link?.OnAir == true;
        Share.IsEnabled = ticket.Length > 0;
        MakeLink.IsEnabled = Share.IsEnabled;
        if (link != null) Info.Text = link.Status;
        From.Text = link?.Origin is { Length: > 0 } label ? "DJ source   /   " + label : "";
        Speed.Text = link?.Tempo ?? "Offline";
        Counters.Text = link?.Stats ?? "";
        Downbeat.IsEnabled = link?.OnAir == true;
        bool fresh = link != null && Environment.TickCount64 - link.Analyzer.Last < 200;
        if (!fresh && link?.Pulse >= 0) Speed.Text = "Waiting for audio";
        double cycle = fresh && link!.Pulse >= 0 ? link.Cycle : 0;
        BeatPhase.Value = cycle % 1;
        BarPhase.Value = cycle / 4;
        Spectrum.Update(fresh ? link!.Analyzer : null);
        LeftLevel.Value = Spectrum.L;
        RightLevel.Value = Spectrum.R;
        for (int n = 0; n < 4; n++)
        {
            var pad = (Label)Steps.Children[n];
            bool on = fresh && n == link?.Pulse;
            pad.Background = on ? Brushes.Aquamarine : Brushes.SlateBlue;
            pad.Foreground = on ? Brushes.Black : Brushes.White;
        }
    }
    void ShareClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ticket); Share.Content = "Invite copied"; } catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    void ResetAccess(object sender, RoutedEventArgs e)
    {
        settings.Key = RandomNumberGenerator.GetBytes(32);
        settings.Trusted.Clear();
        Persist();
        Info.Text = "Old invitations and approvals are invalid.";
    }
    void PingClick(object sender, RoutedEventArgs e) => link?.Check.Start();
    Task<bool> Permit(string identity, string source, CancellationToken cancellation)
    {
        return Dispatcher.InvokeAsync(() =>
        {
            if (cancellation.IsCancellationRequested) return false;
            if (link?.RequirePrompt != true && settings.Allowed(identity)) return true;
            var box = new StackPanel { Margin = new Thickness(22) };
            var prompt = new Window
            {
                Owner = this,
                Content = box,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                Title = "Beat Link · Share audio?",
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            box.Children.Add(new TextBlock
            {
                Text = $"Connection from {source}\nConfirm device ID  {identity[..16]}\n{(sender ? "Send your audio and timing" : "Receive audio and timing")}",
                FontSize = 17,
                Margin = new Thickness(6, 0, 6, 12)
            });
            var options = new WrapPanel();
            box.Children.Add(options);
            bool remember = false;
            void Choice(string text, bool allow, bool day = false)
            {
                var b = new Button { Content = text, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(4) };
                b.Click += delegate { remember = day; prompt.DialogResult = allow; };
                options.Children.Add(b);
            }
            Choice("Decline", false);
            Choice("Accept once", true);
            Choice("Accept for 24 hours", true, true);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(90000);
            using var watch = deadline.Token.Register(() => Dispatcher.InvokeAsync(() => { if (prompt.IsVisible) prompt.Close(); }));
            if (prompt.ShowDialog() != true || deadline.IsCancellationRequested) return false;
            if (link?.RequirePrompt == true && !remember) settings.Trusted.Remove(identity);
            if (remember)
            {
                settings.Trusted[identity] = DateTimeOffset.UtcNow.AddDays(1);
                Persist();
            }
            return true;
        }).Task;
    }
    async void PowerClick(object control, RoutedEventArgs e)
    {
        if (shutdown != null) { shutdown.Cancel(); return; }
        if (EndpointList.SelectedItem is not Route route) return;
        try
        {
            Capture();
            if (!hosting && LocationBox.Text.StartsWith("beatlink://", StringComparison.OrdinalIgnoreCase))
            {
                _ = Dispatcher.InvokeAsync(() => Review(LocationBox.Text)); return;
            }
            if (!int.TryParse(settings.Port, out int port) || port is < 1 or > 65535) throw new FormatException("Invalid TCP port.");
            var timing = (TempoProfile)Timing.SelectedItem;
            if (timing.Kind == TempoKind.Mixxx && MidiDevices.SelectedItem == null) throw new FormatException("Choose the same MIDI port used by Mixxx.");
            int osc = 7000, offset = 0;
            if (timing.Kind == TempoKind.Osc && (!int.TryParse(settings.OscPort, out osc) || osc is < 1 or > 65535))
                throw new FormatException("Enter the OSC input port from Resolume.");
            if (!sender && timing.Kind == TempoKind.Link && (!int.TryParse(settings.Trim, out offset) || offset is < -1000 or > 1000)) throw new FormatException("Use an offset within ±1000 ms.");
            var fields = LocationBox.Text.Trim().Split('#');
            if (!hosting && pendingInvite is { } offer && offer.Address == LocationBox.Text && offer.Send == sender)
                fields = [offer.Address, "i:" + offer.Secret];
            if (!hosting && fields.Length == 2 && fields[1].StartsWith("i:") &&
                MessageBox.Show(this, $"Connect to {Session.Endpoint(fields[0], port).AbsoluteUri}?\n{(sender ? "SEND audio from" : "RECEIVE audio on")} {route.Label}\nTiming: {timing.Name}\nOnly accept if you know the host.", "Accept Beat Link invitation?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!hosting && fields.Length != 2) throw new FormatException("The invite should include an address and private key.");
            if (!hosting || settings.Mode != 0) _ = Session.Endpoint(fields[0], port);
            var options = new Options(route.Key, route.Monitor, settings.Quality == 1, delays[settings.Buffer], offset, settings.Mode, port, fields[0], fields[^1]);
            shutdown = new CancellationTokenSource();
            link = new Session(options, value => Dispatcher.Invoke(() => { ticket = value; }), settings, Permit)
            { Routing = route, Transmit = sender, Timing = timing, OscPort = osc, MidiPort = settings.MidiPort };
            RenderState();
            await Task.Run(() => hosting ? link.Host(shutdown.Token) : link.Join(shutdown.Token));
            Info.Text = "Session ended.";
        }
        catch (Exception ex) { Info.Text = shutdown?.IsCancellationRequested == true ? "Stopped" : ex.GetBaseException().Message; }
        finally
        {
            ticket = "";
            Share.Content = "Copy invite";
            shutdown?.Dispose();
            shutdown = null;
            link = null;
            RenderState();
            if (quitting) Close();
        }
    }
}
