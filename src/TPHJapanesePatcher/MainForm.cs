using System.ComponentModel;
using System.Diagnostics;
using TPHJapanesePatcher.Core;

namespace TPHJapanesePatcher;

internal sealed class MainForm : Form
{
    private const string ActionInstall = "install";
    private const string ActionUninstall = "uninstall";
    private const float NormalFontSize = 9.75f; // ApplicationDefaultFont in the project file

    private readonly List<GameInstallation> _installs;
    private readonly PatchPayload _payload;
    private string? _pendingAction;
    private GameInstallation _game;
    private PatchState? _state;
    private bool _busy;

    /// <summary>One row per installation, only if there are several to choose from.</summary>
    private readonly List<(RadioButton Choice, Label Status)> _choices = new();
    private readonly Label _gamePathLabel = NewValueLabel();
    private readonly Label _sourceLabel = NewValueLabel();
    private readonly Label _versionLabel = NewValueLabel();
    private readonly Label _statusLabel = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 0) };
    private readonly Button _mainButton = new() { AutoSize = false, Margin = new Padding(0, 0, 12, 0) };
    private readonly Button _secondaryButton = new() { AutoSize = false, Visible = false, Margin = new Padding(0) };
    // Screen readers say the accessible names: these two controls have no text of their own next to them.
    private readonly ProgressBar _progress = new()
    {
        Style = ProgressBarStyle.Marquee, Visible = false, Dock = DockStyle.Fill, Height = 6, MarqueeAnimationSpeed = 30,
        AccessibleName = "処理中",
    };
    private readonly TextBox _logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        BackColor = SystemColors.Window, TabStop = false, WordWrap = true, AccessibleName = "処理の記録",
    };
    private readonly LinkLabel _launchLink = new() { Text = "ゲームを起動する", AutoSize = true, Margin = new Padding(0, 6, 16, 0) };
    private readonly LinkLabel _logLink = new() { Text = "ログの保存場所を開く", AutoSize = true, Margin = new Padding(0, 6, 16, 0) };
    private readonly Button _closeButton = new() { Text = "閉じる", Size = new Size(96, 32) };

    public MainForm(List<GameInstallation> installs, GameInstallation? selected, PatchPayload payload, string? pendingAction)
    {
        _installs = installs;
        _payload = payload;
        _pendingAction = pendingAction;
        _game = selected ?? installs[GameInstallation.PickDefault(installs.ConvertAll(ReadState), payload.Info.PatchVersion)];

        // The default font contains the "text size" of the accessibility settings of Windows (up to 225 %).
        // Everything else has to grow with it.
        var textSize = Font.SizeInPoints / NormalFontSize;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"{Program.AppTitle} v{payload.Info.PatchVersion}";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, installs.Count > 1 ? 610 : 540);
        MinimumSize = new Size(560, 480);
        MaximizeBox = false;
        try
        {
            if (Environment.ProcessPath != null)
                Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        }
        catch (Exception)
        {
            // Default icon.
        }

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16, 12, 16, 12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var title = new Label
        {
            Text = Program.AppTitle,
            Font = new Font(Font.FontFamily, 15f * textSize, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
        };
        var description = new Label
        {
            Text = "『Two Point Hospital』（Epic Games 版・Steam 版）を日本語で遊べるようにする非公式パッチです。",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
        };

        // Game information
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (installs.Count > 1)
        {
            var row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var list = NewInstallationList();
            grid.Controls.Add(list, 0, row);
            grid.SetColumnSpan(list, 2);
        }
        AddRow(grid, "場所", _gamePathLabel);
        AddRow(grid, "検出元", _sourceLabel);
        AddRow(grid, "バージョン", _versionLabel);
        var group = new ContentGroupBox
        {
            Text = installs.Count > 1 ? "ゲーム" : $"ゲーム（{_game.EditionName}）",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(10, 6, 10, 6),
            Margin = new Padding(0, 0, 0, 10),
        };
        group.Controls.Add(grid);

        // Status
        var statusRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
        var statusCaption = new Label { Text = "状態：", AutoSize = true, Margin = new Padding(0) };
        _statusLabel.Font = new Font(Font, FontStyle.Bold);
        statusCaption.Font = _statusLabel.Font;
        statusRow.Controls.Add(statusCaption);
        statusRow.Controls.Add(_statusLabel);

        // Buttons
        _mainButton.Font = new Font(Font.FontFamily, 12f * textSize, FontStyle.Bold);
        _mainButton.Size = new Size(240, 48);
        _secondaryButton.Size = new Size(200, 48);
        var buttonRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        buttonRow.Controls.Add(_mainButton);
        buttonRow.Controls.Add(_secondaryButton);

        // Footer
        var links = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        links.Controls.Add(_launchLink);
        links.Controls.Add(_logLink);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(links, 0, 0);
        footer.Controls.Add(_closeButton, 1, 0);

        var disclaimer = new Label
        {
            Text = "このパッチは非公式のファン翻訳です。SEGA および Two Point Studios とは関係ありません。",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 8, 0, 0),
        };

        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // title
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // description
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // game
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // status
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // buttons
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 10)); // progress
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // log
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // footer
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // disclaimer
        root.Controls.Add(title, 0, 0);
        root.Controls.Add(description, 0, 1);
        root.Controls.Add(group, 0, 2);
        root.Controls.Add(statusRow, 0, 3);
        root.Controls.Add(buttonRow, 0, 4);
        root.Controls.Add(_progress, 0, 5);
        root.Controls.Add(_logBox, 0, 6);
        root.Controls.Add(footer, 0, 7);
        root.Controls.Add(disclaimer, 0, 8);
        Controls.Add(root);
        AcceptButton = _mainButton;
        CancelButton = _closeButton;
        // Not a radio button: one that gets the focus selects itself.
        ActiveControl = _mainButton;
        ResumeLayout(true);
        if (textSize > 1) Scale(new SizeF(textSize, textSize));

        _mainButton.Click += async (_, _) =>
            await RunAsync(_state?.Status == PatchStatus.NotInstalled ? ActionInstall : ActionUninstall);
        _secondaryButton.Click += async (_, _) => await RunAsync(ActionInstall);
        _closeButton.Click += (_, _) => Close();
        _launchLink.LinkClicked += (_, _) => LaunchGame();
        _logLink.LinkClicked += (_, _) => OpenLogFolder();

        Logger.MessageLogged += OnMessageLogged;
        FormClosed += (_, _) => Logger.MessageLogged -= OnMessageLogged;
        FormClosing += OnFormClosing;
        Shown += OnShown;

        AppendLog($"日本語化パッチ v{payload.Info.PatchVersion}（翻訳 {payload.Info.TranslationEntries:N0} 件, BepInEx {payload.Info.BepInExVersion}）");
        RefreshState();
    }

    /// <summary>A normal group box does not get higher if its content needs more lines (a long path, for example).</summary>
    private sealed class ContentGroupBox : GroupBox
    {
        public override Size GetPreferredSize(Size proposedSize)
        {
            var frame = Size - DisplayRectangle.Size;
            var width = proposedSize.Width > frame.Width ? proposedSize.Width - frame.Width : 0; // 0: not limited
            return Controls[0].GetPreferredSize(new Size(width, 0)) + frame;
        }
    }

    private static Label NewValueLabel() => new()
    {
        AutoSize = true,
        Margin = new Padding(0, 3, 0, 3),
        UseMnemonic = false,
    };

    /// <summary>Radio buttons to choose the installation, each with its current state.</summary>
    private TableLayoutPanel NewInstallationList()
    {
        // Two installations of the same edition can only be told apart by their folders.
        var withFolders = _installs.DistinctBy(i => i.EditionName).Count() < _installs.Count;
        var list = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        list.ColumnStyles.Add(withFolders ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        list.ColumnStyles.Add(withFolders ? new ColumnStyle(SizeType.AutoSize) : new ColumnStyle(SizeType.Percent, 100));
        foreach (var install in _installs)
        {
            var sameEdition = _installs.Count(i => i.EditionName == install.EditionName) > 1;
            var choice = new RadioButton
            {
                Text = sameEdition ? $"{install.EditionName}（{install.Directory}）" : install.EditionName,
                AutoSize = true,
                UseMnemonic = false,
                Checked = install == _game,
                Margin = new Padding(0, 2, 20, 2),
            };
            if (withFolders) // Cuts off a long path, and shows it when the mouse is over it.
            {
                choice.AutoSize = false;
                choice.AutoEllipsis = true;
                choice.Dock = DockStyle.Fill;
            }
            choice.CheckedChanged += (_, _) =>
            {
                if (!choice.Checked) return;
                _game = install;
                RefreshState();
            };
            var status = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 0, 2) };
            list.Controls.Add(choice);
            list.Controls.Add(status);
            _choices.Add((choice, status));
        }
        return list;
    }

    private static void AddRow(TableLayoutPanel grid, string caption, Control value)
    {
        var row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label
        {
            Text = caption,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 3, 12, 3),
        }, 0, row);
        grid.Controls.Add(value, 1, row);
    }

    /// <summary>With a small screen or large letters, the window would not fit. The log gets less space then.</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        if (Width > area.Width) (Left, Width) = (area.Left, area.Width);
        if (Height > area.Height) (Top, Height) = (area.Top, area.Height);
    }

    private void OnShown(object? sender, EventArgs e)
    {
        if (_pendingAction == null) return;
        var action = _pendingAction;
        _pendingAction = null;
        BeginInvoke(async () => await RunAsync(action));
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_busy) return;
        e.Cancel = true;
        MessageBox.Show(this, "処理中です。終わるまでお待ちください。", Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void OnMessageLogged(string message)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
            BeginInvoke(() => AppendLog(message));
        else
            AppendLog(message);
    }

    private void AppendLog(string message)
    {
        if (_logBox.TextLength > 0) _logBox.AppendText(Environment.NewLine);
        _logBox.AppendText(message.ReplaceLineEndings());
    }

    private PatchState ReadState(GameInstallation install)
    {
        try
        {
            return new Patcher(install.Directory, _payload).GetState();
        }
        catch (Exception e)
        {
            Logger.Write($"状態を確認できません（{install.Directory}）: {e.Message}");
            return new PatchState(PatchStatus.Incomplete, null, false, false, false, null);
        }
    }

    private static (string Text, Color Color) Describe(PatchState state) => state.Status switch
    {
        PatchStatus.NotInstalled => ("日本語化されていません", SystemColors.ControlText),
        PatchStatus.Installed => ($"日本語化済み（v{state.InstalledVersion ?? "?"}）", Green),
        _ when state.LoaderDisabled => ("BepInEx が無効になっています", Orange),
        _ => ("日本語化パッチのファイルが一部ありません", Orange),
    };

    // Dark enough to be read well on the grey of the window (contrast 5 : 1).
    // The contrast themes of Windows have another background: there the status has the colour of the other texts.
    private static Color Green => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(24, 112, 24);
    private static Color Orange => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(168, 67, 0);

    private void RefreshState()
    {
        var states = _installs.ConvertAll(ReadState);
        for (var i = 0; i < _choices.Count; i++)
            (_choices[i].Status.Text, _choices[i].Status.ForeColor) = Describe(states[i]);

        _state = states[_installs.IndexOf(_game)];
        _gamePathLabel.Text = _game.Directory;
        _sourceLabel.Text = _game.SourceDisplayName;
        _versionLabel.Text = _game.GameVersion ?? "不明";
        _launchLink.Visible = _game.LaunchUri != null;
        (_statusLabel.Text, _statusLabel.ForeColor) = Describe(_state);

        var payloadVersion = _payload.Info.PatchVersion;
        switch (_state.Status)
        {
            case PatchStatus.NotInstalled:
                _mainButton.Text = "日本語化する";
                _secondaryButton.Visible = false;
                break;

            case PatchStatus.Installed:
                _mainButton.Text = "元に戻す";
                var cmp = CompareVersions(payloadVersion, _state.InstalledVersion);
                _secondaryButton.Visible = cmp != 0;
                _secondaryButton.Text = cmp > 0 ? $"v{payloadVersion} に更新する" : $"v{payloadVersion} に置き換える";
                break;

            default:
                _mainButton.Text = "元に戻す";
                _secondaryButton.Text = "修復する";
                _secondaryButton.Visible = true;
                break;
        }
    }

    private static int CompareVersions(string a, string? b)
    {
        if (b == null) return 1;
        if (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb)) return va.CompareTo(vb);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
    }

    private async Task RunAsync(string action)
    {
        if (_busy) return;

        // Uninstalled or moved while this window was open. What is left of the patch can still be removed.
        if (!GameIds.LooksLikeGameFolder(_game.Directory) && (action == ActionInstall || !Directory.Exists(_game.Directory)))
        {
            RefreshState();
            Error("ゲームが見つかりません。アンインストールされたか、移動された可能性があります。\n\n" + _game.Directory);
            return;
        }

        if (GameFolder.IsGameRunning(_installs.Where(i => i != _game).Select(i => i.Directory)))
        {
            Warn("Two Point Hospital が起動しています。\nゲームを終了してから、もう一度お試しください。");
            return;
        }

        if (!GameFolder.CanWrite(_game.Directory))
        {
            if (Program.IsElevated)
            {
                Error("ゲームのフォルダーに書き込めません。\n\n" + _game.Directory +
                      "\n\nウイルス対策ソフトがフォルダーへの書き込みを止めていないか確認してください。");
                return;
            }
            if (Ask("ゲームのフォルダーに書き込むには、管理者の権限が必要です。\n管理者として実行し直しますか？"))
            {
                if (RestartElevated(action)) Close();
            }
            return;
        }

        if (action == ActionInstall && _game.IsBusy
            && !Ask($"{_game.LauncherName} で、ゲームのインストールまたは更新が終わっていない可能性があります。\nこのまま続けますか？"))
            return;

        SetBusy(true);
        var completed = false;
        string? errorText = null;
        try
        {
            var patcher = new Patcher(_game.Directory, _payload, Logger.Write);
            if (action == ActionInstall)
            {
                Logger.Write("日本語化を開始します: " + _game.Directory);
                await Task.Run(patcher.Install);
                Logger.Write("日本語化が完了しました。");
                completed = true;
            }
            else
            {
                Logger.Write("元に戻します: " + _game.Directory);
                var outcome = await Task.Run(() => patcher.Uninstall(AskAboutBepInEx));
                if (outcome == UninstallOutcome.Removed)
                {
                    Logger.Write("元に戻しました。");
                    completed = true;
                }
            }
        }
        catch (PatchException e)
        {
            Logger.Write("エラー: " + e.Message + (e.InnerException != null ? Environment.NewLine + e.InnerException : ""));
            errorText = e.Message;
        }
        catch (Exception e)
        {
            Logger.Write("予期しないエラー: " + e);
            errorText = "予期しないエラーが発生しました。\n\n" + e.Message + $"\n\nログ: {Logger.FilePath}";
        }
        finally
        {
            // Show the new state before any message box appears.
            SetBusy(false);
            RefreshState();
        }

        if (errorText != null)
        {
            Error(errorText);
            return;
        }
        if (!completed) return;

        if (action == ActionInstall)
        {
            const string done = "日本語化が完了しました。\n\n" +
                                "ゲームを起動すると日本語で表示されます。\n" +
                                "（ゲームの［設定］→［言語］で、ほかの言語に切り替えることもできます）";
            if (_game.LaunchUri == null)
                Info(done);
            else if (Ask(done + "\n\n今すぐゲームを起動しますか？", MessageBoxIcon.Information))
                LaunchGame();
        }
        else
        {
            Info("元に戻しました。\n日本語化パッチで追加したファイルを削除しました。");
        }
    }

    private ForeignModsChoice AskAboutBepInEx(IReadOnlyList<string> otherFiles, bool addedByPatch)
    {
        var text = "";
        if (otherFiles.Count > 0)
            text = "BepInEx フォルダーに、日本語化パッチ以外の MOD のファイルが見つかりました。\n\n" +
                   string.Join("\n", otherFiles.Take(8).Select(f => "・" + f.Replace('/', '\\'))) +
                   (otherFiles.Count > 8 ? $"\n…ほか {otherFiles.Count - 8} 件" : "") + "\n\n";
        text += addedByPatch
            ? "BepInEx（MOD を読み込む仕組み）は、日本語化パッチが追加したものです。\n\n" +
              "［はい］　　　BepInEx とほかの MOD もすべて削除して、日本語化する前の状態に戻す\n" +
              "［いいえ］　　日本語化パッチだけを削除し、BepInEx とほかの MOD は残す\n"
            : "日本語化したときの記録が見つからないため、BepInEx（MOD を読み込む仕組み）が日本語化する前からあったかどうかを確認できません。\n" +
              "自分で BepInEx を入れた覚えがなければ、［はい］を選んでください。\n\n" +
              "［はい］　　　BepInEx フォルダーも、中のファイルごとすべて削除する\n" +
              "［いいえ］　　日本語化パッチだけを削除し、BepInEx は残す\n";
        text += "［キャンセル］何もしない";

        return Invoke(() => MessageBox.Show(this, text, Program.AppTitle,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) switch
            {
                DialogResult.Yes => ForeignModsChoice.RemoveEverything,
                DialogResult.No => ForeignModsChoice.KeepBepInEx,
                _ => ForeignModsChoice.Cancel,
            });
    }

    private bool RestartElevated(string action)
    {
        try
        {
            var args = string.Join(" ",
                "--game-dir", Options.Quote(_game.Directory),
                "--source", _game.Source.ToString(),
                "--action", action);
            Logger.Write("管理者として実行し直します。");
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            Logger.Write("管理者としての実行がキャンセルされました。");
            return false;
        }
        catch (Exception e)
        {
            Logger.Write("管理者として実行できませんでした: " + e.Message);
            Error("管理者として実行できませんでした。\n\n" + e.Message);
            return false;
        }
    }

    private void LaunchGame()
    {
        if (_game.LaunchUri is not { } uri) return;
        try
        {
            Logger.Write($"{_game.LauncherName} 経由でゲームを起動します。");
            if (Program.IsElevated)
                // Explorer opens the link with normal user rights.
                StartExplorer(uri);
            else
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Logger.Write("ゲームを起動できませんでした: " + e.Message);
            Error($"ゲームを起動できませんでした。\n{_game.LauncherName} から起動してください。\n\n" + e.Message);
        }
    }

    /// <summary>With the full path: Windows would look for "explorer.exe" next to the patcher first.</summary>
    private static void StartExplorer(string argument)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer, "\"" + argument + "\"") { UseShellExecute = false })?.Dispose();
    }

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(Logger.Directory);
            StartExplorer(Logger.Directory);
        }
        catch (Exception e)
        {
            Error("フォルダーを開けませんでした。\n\n" + e.Message);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        // First: a radio button that receives the focus of a disabled button would select itself.
        foreach (var (choice, _) in _choices) choice.Enabled = !busy;
        _mainButton.Enabled = !busy;
        _secondaryButton.Enabled = !busy;
        _closeButton.Enabled = !busy;
        _launchLink.Enabled = !busy;
        _progress.Visible = busy;
        UseWaitCursor = busy;
    }

    private void Info(string text) =>
        MessageBox.Show(this, text, Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void Warn(string text) =>
        MessageBox.Show(this, text, Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private void Error(string text) =>
        MessageBox.Show(this, text, Program.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);

    private bool Ask(string text, MessageBoxIcon icon = MessageBoxIcon.Question) =>
        MessageBox.Show(this, text, Program.AppTitle, MessageBoxButtons.YesNo, icon) == DialogResult.Yes;
}
