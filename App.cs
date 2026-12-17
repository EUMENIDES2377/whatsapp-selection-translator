using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var instance = new Mutex(true, @"Local\WhatsAppSelectionTranslator", out first))
        {
            if (!first)
            {
                PanelWindow.Reopen();
                return;
            }
            using (var app = new TrayApp()) Application.Run(app);
        }
    }
}

internal sealed class PanelWindow : Form
{
    private const string Caption = "WhatsApp 翻译面板";
    private const int ShowPanelMessage = 0x8427;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    internal static void Reopen()
    {
        IntPtr handle = FindWindow(null, Caption);
        if (handle != IntPtr.Zero) PostMessage(handle, ShowPanelMessage, IntPtr.Zero, IntPtr.Zero);
    }

    internal IntPtr PreviousWindow { get; private set; }

    internal PanelWindow(Action selection, Action clipboard, Action settings)
    {
        Text = Caption;
        Font = new Font("Microsoft YaHei UI", 10);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MinimizeBox = true;
        MaximizeBox = false;
        TopMost = true;
        ClientSize = new Size(328, 48);
        StartPosition = FormStartPosition.Manual;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(Math.Max(area.Left, area.Right - Width - 24), area.Top + 104);
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(7, 6, 7, 0) };
        row.Controls.Add(ActionButton("翻译选区", 108, true, selection));
        row.Controls.Add(ActionButton("翻译剪贴板", 110, false, clipboard));
        row.Controls.Add(ActionButton("设置", 59, false, settings));
        Controls.Add(row);
    }

    private static Label ActionButton(string text, int width, bool primary, Action action)
    {
        // A Label receives mouse clicks without taking keyboard focus from WhatsApp.
        var button = new Label { Text = text, AccessibleRole = AccessibleRole.PushButton, TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(width, 31), Cursor = Cursors.Hand, BorderStyle = BorderStyle.FixedSingle,
            BackColor = primary ? Color.FromArgb(5, 105, 79) : SystemColors.Control,
            ForeColor = primary ? Color.White : SystemColors.ControlText };
        button.Click += (s, e) => action();
        return button;
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0021) // WM_MOUSEACTIVATE
        {
            message.Result = new IntPtr(3); // MA_NOACTIVATE
            return;
        }
        if (message.Msg == 6 && (message.WParam.ToInt64() & 0xffff) != 0)
            PreviousWindow = message.LParam; // WM_ACTIVATE
        const int WmSysCommand = 0x0112;
        const int ScMinimize = 0xF020;
        if (message.Msg == WmSysCommand && (message.WParam.ToInt64() & 0xfff0) == ScMinimize)
        {
            Hide();
            return;
        }

        if (message.Msg == ShowPanelMessage) Show();
        base.WndProc(ref message);
    }
}

internal sealed class TrayApp : ApplicationContext
{
    private readonly PanelWindow panel;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private Settings current;
    private bool exiting;
    private SettingsWindow settingsWindow;
    private ResultWindow popup;
    private CancellationTokenSource active;

    internal TrayApp()
    {
        string startupError = null;
        try { current = Settings.Load(Settings.Folder); }
        catch (Exception)
        {
            current = new Settings();
            startupError = "无法读取设置，请在设置窗口重新保存。";
        }
        panel = new PanelWindow(async () => await Translate(true), async () => await Translate(false), () => OpenSettings());
        panel.FormClosing += (s, e) =>
        {
            if (exiting || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            panel.Hide();
        };
        menu.Items.Add("显示翻译面板", null, (s, e) => panel.Show());
        menu.Items.Add("翻译剪贴板", null, async (s, e) => await Translate(false));
        menu.Items.Add("设置", null, (s, e) => OpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (s, e) => ExitThread());
        tray = new NotifyIcon { Text = "WhatsApp 选区翻译", Icon = SystemIcons.Information, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (s, e) => panel.Show();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        panel.Show();
        if (startupError != null) OpenSettings(startupError);
    }

    private void Save(Settings proposed, string key, bool clear)
    {
        if (proposed.Endpoint.Length > 0) proposed.Endpoint = Translator.CompletionUri(proposed.Endpoint).AbsoluteUri;
        if (key.Any(char.IsWhiteSpace)) throw new ToolError("API 密钥中不能有空白字符。");
        if (key.Length > 0 && (proposed.Endpoint.Length == 0 || proposed.Model.Length == 0))
            throw new ToolError("保存 API 密钥前请填写接口地址和模型 ID。");
        proposed.ProtectedKey = clear ? "" : key.Length > 0 ? Settings.Encrypt(key) :
            string.Equals(proposed.Endpoint, current.Endpoint, StringComparison.Ordinal) ? current.ProtectedKey : "";
        if (proposed.Offline && (!Path.IsPathRooted(proposed.Python) || !File.Exists(proposed.Python)))
            throw new ToolError("请先选择包含离线模型的运行库目录中的 python.exe。");
        proposed.Save(Settings.Folder);
        current = proposed;
    }

    private void OpenSettings(string error = null)
    {
        if (settingsWindow == null || settingsWindow.IsDisposed)
        {
            settingsWindow = new SettingsWindow(current, Save, async () => await Translate(false), error);
            settingsWindow.Show();
        }
        settingsWindow.WindowState = FormWindowState.Normal;
        settingsWindow.Activate();
    }

    private async Task Translate(bool selection)
    {
        if (active != null) return;
        using (var operation = new CancellationTokenSource())
        {
            active = operation;
            ResultWindow result = null;
            try
            {
                string input = selection ? await Native.CaptureSelection(panel.Handle, panel.PreviousWindow) : Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(input)) throw new ToolError("剪贴板中没有可翻译的文字。");
                result = ShowResult("正在翻译…", "", () => operation.Cancel());
                var translated = await Translator.Run(input, current, operation.Token);
                if (!result.IsDisposed) result.Display(translated.Status, translated.Text, true);
            }
            catch (OperationCanceledException) {}
            catch (Exception e)
            {
                var reason = e is ToolError ? e.Message :
                    e is System.Runtime.InteropServices.ExternalException ? "无法打开剪贴板，请稍后重试。" : "翻译失败，请检查设置后重试。";
                if (result == null) ShowResult("无法翻译", reason);
                else if (!result.IsDisposed) result.Display("无法翻译", reason, false);
            }
            finally
            {
                if (result != null) result.OnDismiss = null;
                active = null;
            }
        }
    }

    private ResultWindow ShowResult(string status, string value, Action dismiss = null)
    {
        if (popup != null && !popup.IsDisposed) popup.Close();
        popup = new ResultWindow { OnDismiss = dismiss };
        popup.Display(status, value, false);
        popup.Show();
        popup.Activate();
        return popup;
    }

    protected override void ExitThreadCore()
    {
        exiting = true;
        if (active != null) active.Cancel();
        if (popup != null && !popup.IsDisposed) popup.Close();
        if (settingsWindow != null && !settingsWindow.IsDisposed) settingsWindow.Close();
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
        panel.Dispose();
        base.ExitThreadCore();
    }
}

internal sealed class ResultWindow : Form
{
    private readonly Label status = new Label();
    private readonly TextBox text = new TextBox();
    private readonly Button copy = new Button { Text = "复制译文", AutoSize = true };
    internal Action OnDismiss;

    internal ResultWindow()
    {
        Text = "WhatsApp 选区翻译";
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 10);
        MinimumSize = new Size(380, 220);
        ClientSize = new Size(520, 264);
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(Math.Max(screen.Left, screen.Right - Width - 20),
            Math.Max(screen.Top, screen.Bottom - Height - 20));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 3, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        status.AutoSize = true;
        status.Margin = new Padding(3, 0, 3, 8);
        text.Multiline = true;
        text.ReadOnly = true;
        text.BackColor = SystemColors.Window;
        text.Dock = DockStyle.Fill;
        text.ScrollBars = ScrollBars.Vertical;
        var close = new Button { Text = "关闭 (Esc)", AutoSize = true, DialogResult = DialogResult.Cancel };
        close.Click += (s, e) => Close();
        CancelButton = close;
        copy.Click += (s, e) =>
        {
            try { Clipboard.SetText(text.Text); copy.Text = "已复制"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Text = "复制失败，重试"; }
        };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange(new Control[] { close, copy });
        layout.Controls.Add(status);
        layout.Controls.Add(text);
        layout.Controls.Add(actions);
        Controls.Add(layout);
        FormClosed += (s, e) => { if (OnDismiss != null) OnDismiss(); };
    }

    internal void Display(string caption, string value, bool canCopy)
    {
        status.Text = caption;
        status.MaximumSize = new Size(ClientSize.Width - 35, 0);
        text.Text = Regex.Replace(value, @"\r?\n", Environment.NewLine);
        text.SelectionStart = 0;
        copy.Enabled = canCopy;
        copy.Text = "复制译文";
    }
}

internal sealed class SettingsWindow : Form
{
    private readonly TextBox endpoint = new TextBox { Dock = DockStyle.Fill };
    private readonly ComboBox model = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly TextBox secret = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly TextBox python = new TextBox { Dock = DockStyle.Fill };
    private readonly CheckBox clear = new CheckBox { Text = "清除已保存的密钥", AutoSize = true };
    private readonly CheckBox offline = new CheckBox { Text = "在线失败时使用本机 Argos 语言包", AutoSize = true };
    private readonly Label feedback = new Label { AutoSize = true, MaximumSize = new Size(570, 0) };

    internal SettingsWindow(Settings settings, Action<Settings, string, bool> save, Action clipboard, string error)
    {
        Text = "WhatsApp 选区翻译 · 设置";
        Font = new Font("Microsoft YaHei UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(600, 420);
        ClientSize = new Size(630, 395);
        MinimizeBox = true;
        MaximizeBox = false;
        Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) Close(); };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(17), ColumnCount = 2, AutoScroll = true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        endpoint.Text = string.IsNullOrWhiteSpace(settings.Endpoint) ? "https://api.deepseek.com/chat/completions" : settings.Endpoint;
        model.Items.AddRange(new object[] { "deepseek-flash", "deepseek-v4-pro" });
        model.Text = string.IsNullOrWhiteSpace(settings.Model) && string.IsNullOrWhiteSpace(settings.Endpoint) ? "deepseek-flash" : settings.Model;
        offline.Checked = settings.Offline;
        python.Text = settings.Python;

        AddWide(layout, "先在 WhatsApp 拖选消息，再点面板的「翻译选区」。");
        AddRow(layout, "接口地址", endpoint);
        AddRow(layout, "模型 ID", model);
        AddRow(layout, "API 密钥", secret);
        AddRow(layout, null, clear);
        AddRow(layout, null, offline);
        var browse = new Button { Text = "浏览…", Dock = DockStyle.Right, Width = 75 };
        var path = new Panel { Dock = DockStyle.Fill, Height = 30 };
        path.Controls.Add(python);
        path.Controls.Add(browse);
        AddRow(layout, "离线 Python", path);
        browse.Click += (s, e) =>
        {
            using (var dialog = new OpenFileDialog { Filter = "Python 解释器|python.exe", CheckFileExists = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) python.Text = dialog.FileName;
        };
        offline.CheckedChanged += (s, e) => path.Enabled = offline.Checked;
        path.Enabled = offline.Checked;

        feedback.Text = error ?? (string.IsNullOrEmpty(settings.ProtectedKey) ? "API 密钥将由 Windows DPAPI 加密保存。" :
            "已保存密钥。接口地址相同时，留空保留现有密钥。");
        int row = layout.RowCount++;
        layout.Controls.Add(feedback, 0, row);
        layout.SetColumnSpan(feedback, 2);
        var apply = new Button { Text = "保存并返回托盘", AutoSize = true };
        apply.Click += (s, e) =>
        {
            try
            {
                save(new Settings
                {
                    Endpoint = endpoint.Text.Trim(), Model = model.Text.Trim(),
                    Python = python.Text.Trim(), Offline = offline.Checked
                }, secret.Text.Trim(), clear.Checked);
                secret.Clear();
                Close();
            }
            catch (Exception ex) { feedback.Text = ex is ToolError ? ex.Message : "无法保存设置，请检查当前用户的设置目录权限。"; }
        };
        AcceptButton = apply;
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(apply);
        var paste = new Button { Text = "翻译剪贴板", AutoSize = true };
        paste.Click += (s, e) => clipboard();
        actions.Controls.Add(paste);
        AddRow(layout, null, actions);
        Controls.Add(layout);
    }

    private static void AddWide(TableLayoutPanel table, string value)
    {
        var label = new Label { Text = value, AutoSize = true, Margin = new Padding(3, 3, 3, 12) };
        table.Controls.Add(label, 0, table.RowCount++);
        table.SetColumnSpan(label, 2);
    }

    private static void AddRow(TableLayoutPanel table, string label, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (label != null)
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        table.Controls.Add(control, 1, row);
    }
}
