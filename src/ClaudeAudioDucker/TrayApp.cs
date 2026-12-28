using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClaudeAudioDucker;

internal sealed class TrayApp : ApplicationContext
{
    private readonly AudioMonitor monitor;
    private readonly ContextMenuStrip menu = new();
    private readonly NotifyIcon tray;
    private readonly SessionWindow sessionWindow;
    private Options options = Preferences.Load();
    private readonly ToolStripMenuItem update = new() { Visible = false };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60_000 };
    private string? availableUpdate;
    private bool updating;
    private bool disposed;

    public TrayApp()
    {
        var status = new ToolStripMenuItem { Enabled = false };
        var active = new ToolStripMenuItem("Automatic volume reduction");
        var settings = new ToolStripMenuItem("Settings ...");
        var startup = new ToolStripMenuItem("Start with Windows");
        var about = new ToolStripMenuItem("About ...");
        var exit = new ToolStripMenuItem("Exit");

        monitor = new AudioMonitor(options);
        active.Click += (_, _) => Save(options with { Enabled = !options.Enabled });
        settings.Click += (_, _) => OpenSettings();
        startup.Click += (_, _) => ChangeStartup();
        about.Click += async (_, _) => await ShowAboutAsync();
        exit.Click += (_, _) => ExitThread();
        menu.Opening += (_, _) =>
        {
            status.Text = monitor.Status;
            active.Checked = options.Enabled;
            startup.Checked = ReadStartup();
        };
        update.Click += async (_, _) => await UpdateAsync();
        menu.Items.AddRange([status, new ToolStripSeparator(), active, settings, startup, update, about,
            new ToolStripSeparator(), exit]);

        tray = new NotifyIcon
        {
            Icon = new Icon(typeof(TrayApp).Assembly.GetManifestResourceStream("duck.ico")!, SystemInformation.SmallIconSize),
            Text = "Claude Audio Ducker",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => OpenSettings();

        sessionWindow = new SessionWindow(ExitThread);

        // First check a minute after start, then once a day.
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = (int)TimeSpan.FromDays(1).TotalMilliseconds;
            await CheckInBackgroundAsync();
        };
        updateTimer.Start();
        tray.BalloonTipClicked += async (_, _) => await UpdateAsync();
    }

    private async Task CheckInBackgroundAsync()
    {
        if (!options.CheckForUpdates || updating)
            return;
        try
        {
            if (await Updater.FindNewerAsync() is not { } tag || tag == availableUpdate || disposed)
                return;
            Offer(tag);
            tray.ShowBalloonTip(10_000, "Claude Audio Ducker", $"Version {tag} is available. Click to install it.",
                ToolTipIcon.Info);
        }
        // Offline or rate limited: the next check tries again.
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException
            or KeyNotFoundException) { }
    }

    // The menu only has an update entry once a newer version has been found.
    private void Offer(string tag)
    {
        availableUpdate = tag;
        update.Text = $"Install update {tag} ...";
        update.Visible = true;
    }

    private async Task UpdateAsync()
    {
        if (updating)
            return;
        updating = true;
        update.Enabled = false;
        try
        {
            if (await Updater.FindNewerAsync() is not { } tag)
            {
                MessageBox.Show($"You have the latest version ({Updater.Current}).", "Claude Audio Ducker",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Offer(tag);
            if (!ConfirmUpdate(tag))
                return;

            await Updater.InstallAsync(tag);
            ExitThread();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException
            or KeyNotFoundException or IOException or UnauthorizedAccessException or InvalidDataException
            or CryptographicException or InvalidOperationException or Sigstore.VerificationException or System.ComponentModel.Win32Exception)
        {
            ShowError("The update was not installed.", error);
        }
        finally
        {
            updating = false;
            if (!disposed)
                update.Enabled = true;
        }
    }

    private async Task ShowAboutAsync()
    {
        string published;
        try
        {
            published = await Updater.PublishedAsync() is { } date
                ? $"Published on {date.LocalDateTime:d}"
                : "This version has not been published.";
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException
            or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            published = "Publication date unavailable (GitHub could not be reached).";
        }

        var github = new TaskDialogButton("Open GitHub");
        var check = new TaskDialogButton("Check for updates");
        var page = new TaskDialogPage
        {
            Caption = "About",
            Heading = "Claude Audio Ducker",
            Text = $"Version {Updater.Current}{Environment.NewLine}{published}",
            Buttons = { check, github, TaskDialogButton.Close }
        };
        var choice = TaskDialog.ShowDialog(page);
        if (choice == check)
            await UpdateAsync();
        else if (choice == github)
            Process.Start(new ProcessStartInfo(Updater.ProjectPage) { UseShellExecute = true })?.Dispose();
    }

    private static bool ConfirmUpdate(string tag)
    {
        var install = new TaskDialogButton("Install");
        var view = new TaskDialogButton("View on GitHub");
        // A button belongs to one page only, so the same page is shown again.
        var page = new TaskDialogPage
        {
            Caption = "Claude Audio Ducker",
            Heading = $"Install version {tag}?",
            Text = "The download is verified before it is started.",
            Buttons = { install, view, TaskDialogButton.Cancel },
            DefaultButton = TaskDialogButton.Cancel
        };
        while (true)
        {
            var choice = TaskDialog.ShowDialog(page);
            if (choice != view)
                return choice == install;
            // The question stays open while the release notes are read.
            Process.Start(new ProcessStartInfo(Updater.ReleasePage(tag)) { UseShellExecute = true })?.Dispose();
        }
    }

    private static bool ReadStartup()
    {
        try { return Preferences.StartsWithWindows(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static void ChangeStartup()
    {
        try { Preferences.SetStartWithWindows(!Preferences.StartsWithWindows()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            ShowError("Could not change the Windows startup setting.", error);
        }
    }

    private void OpenSettings()
    {
        using var dialog = new SettingsDialog(options);
        if (dialog.ShowDialog() == DialogResult.OK)
            Save(dialog.Selection);
    }

    private void Save(Options selection)
    {
        try
        {
            Preferences.Save(selection);
            options = selection;
            monitor.Configure(selection);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("Could not save your settings.", error);
        }
    }

    private static void ShowError(string message, Exception error) =>
        MessageBox.Show($"{message}{Environment.NewLine}{error.Message}", "Claude Audio Ducker",
            MessageBoxButtons.OK, MessageBoxIcon.Error);

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            updateTimer.Dispose();
            monitor.Dispose();
            sessionWindow.DestroyHandle();
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class SessionWindow : NativeWindow
    {
        private readonly Action endSession;

        public SessionWindow(Action endSession)
        {
            this.endSession = endSession;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message message)
        {
            const int wmEndSession = 0x0016;
            if (message.Msg == wmEndSession && message.WParam != 0)
                endSession();

            base.WndProc(ref message);
        }
    }
}
