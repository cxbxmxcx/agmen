using System.Windows;
using System.Windows.Threading;
using Agmen.Services;
using MessageBox = System.Windows.MessageBox;
using WinForms = System.Windows.Forms;

namespace Agmen;

/// <summary>
/// Updates for the installed Agmen: a check a minute after start and then every few hours, a
/// tray item and a sidebar button once a newer version is downloaded and verified, and the
/// restart that installs it. Every workspace of the installation exits together for it and
/// starts again on the new version.
/// </summary>
public partial class App
{
    private WinForms.ToolStripMenuItem? _updateItem;
    private DispatcherTimer? _updateTimer;
    private bool _exitingForUpdate;

    private void StartUpdates(WinForms.ContextMenuStrip menu)
    {
        if (!Updater.Eligible || _workspace is null) return;
        _updateItem = new WinForms.ToolStripMenuItem("Update and restart") { Visible = false };
        _updateItem.Font = new System.Drawing.Font(_updateItem.Font, System.Drawing.FontStyle.Bold);
        _updateItem.Click += (_, _) => RestartForUpdate();
        menu.Items.Insert(0, _updateItem);
        var check = new WinForms.ToolStripMenuItem("Check for updates") { CheckOnClick = true, Checked = Updater.LoadSettings().Check };
        check.CheckedChanged += (_, _) =>
        {
            var settings = Updater.LoadSettings();
            settings.Check = check.Checked;
            Updater.SaveSettings(settings);
            if (check.Checked) _ = CheckForUpdateAsync(force: true);
        };
        menu.Items.Insert(Math.Max(0, menu.Items.Count - 2), check);
        _workspace.UpdateRequested += RestartForUpdate;

        // When any workspace of this installation starts the update, every one of them exits for it.
        var signal = Updater.ExitSignal();
        new Thread(() =>
        {
            signal.WaitOne();
            Dispatcher.BeginInvoke(ExitForUpdate);
        }) { IsBackground = true, Name = "Agmen update signal" }.Start();

        ShowUpdate(Updater.ReadyUpdate());
        if (Updater.TakeProblem() is { } problem)
        {
            Log.Write($"update: not installed: {problem}");
            _tray?.ShowBalloonTip(15000, _label, $"Agmen wasn't updated, and is still version {Updater.Current}. {problem} Choose Update and restart to try again.",
                WinForms.ToolTipIcon.Warning);
        }
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync(force: false);
        _updateTimer.Start();
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            await CheckForUpdateAsync(force: false);
        });
    }

    private async Task CheckForUpdateAsync(bool force)
    {
        if (_exitingForUpdate) return;
        Updater.Staged? ready;
        bool fresh;
        try { (ready, fresh) = await Task.Run(() => Updater.CheckAsync(force)); }
        catch (Exception ex)
        {
            // Nothing awaits the timer's checks, so an exception here would close the workspace and every session in it.
            Log.Write($"update: check failed: {ex}");
            return;
        }
        ShowUpdate(ready);
        if (fresh && ready is not null && _tray is not null)
            _tray.ShowBalloonTip(10000, _label, $"Agmen {ready.Version} is ready. Choose Update and restart in the tray menu or the workspace sidebar; your sessions come back after it.",
                WinForms.ToolTipIcon.Info);
    }

    private void ShowUpdate(Updater.Staged? ready)
    {
        if (_updateItem is not null)
        {
            _updateItem.Visible = ready is not null;
            _updateItem.Text = ready is null ? "Update and restart" : $"Update to Agmen {ready.Version} and restart";
        }
        _workspace?.SetUpdateReady(ready?.Version);
    }

    /// <summary>The user chose to update: confirm, start the script that installs it, and exit with every other workspace.</summary>
    private void RestartForUpdate()
    {
        if (Updater.ReadyUpdate() is not { } ready)
        {
            ShowUpdate(null);
            return;
        }
        int busy = _workspace?.Tabs.Count(t => t.IsBusy) ?? 0;
        var answer = MessageBox.Show(
            $"Update Agmen to {ready.Version} now?\n\n"
            + "Every Agmen workspace closes, the update installs, and the workspaces open again with their sessions, "
            + "which resume their conversations."
            + (busy == 0 ? "" : $"\n\n{busy} session{(busy == 1 ? " is" : "s are")} working here, and that work is interrupted."),
            "Update Agmen", MessageBoxButton.OKCancel, busy == 0 ? MessageBoxImage.Question : MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;
        try { Updater.BeginRestart(ready); }
        catch (Exception ex)
        {
            Log.Write($"update: couldn't start: {ex}");
            MessageBox.Show($"Couldn't start the update: {ex.Message}", "Update Agmen", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        ExitForUpdate();
    }

    /// <summary>Save, record this workspace to start again after the update, stop its sessions and exit.</summary>
    private void ExitForUpdate()
    {
        if (_exitingForUpdate) return;
        _exitingForUpdate = true;
        _updateTimer?.Stop();
        try { Updater.RememberToRestart(); }
        catch (Exception ex) { Log.Write($"update: couldn't record this workspace for the restart: {ex.Message}"); }
        Log.Write("update: exiting for the update");
        _workspace?.ShutdownTabs();
        if (_tray is not null) _tray.Visible = false;
        _tray?.Dispose();
        Shutdown();
    }
}
