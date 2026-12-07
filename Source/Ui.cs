using System.Diagnostics;

namespace ModelManager;

static class Ui
{
    public static readonly Color Ink = Color.FromArgb(28, 45, 60);
    public static readonly Color Paper = Color.FromArgb(241, 246, 249);
    public static readonly Color Teal = Color.FromArgb(10, 108, 103);
    public static Button Button(string label, Action click, bool accent = false)
    {
        var button = new Button { Text = label, AutoSize = true, Height = 34, Padding = new(7, 2, 7, 2),
            FlatStyle = FlatStyle.Flat, BackColor = accent ? Teal : Color.White, ForeColor = accent ? Color.White : Ink };
        button.FlatAppearance.BorderColor = accent ? Teal : Color.FromArgb(202, 215, 222);
        button.Click += (_, _) => click();
        return button;
    }
    public static FlowLayoutPanel Flow() => new() { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Padding = new(0, 4, 0, 4) };
    public static Label Label(string text) => new() { Text = text, AutoSize = true, ForeColor = Ink, Margin = new(4, 9, 7, 3) };
    public static Form Dialog(string title, int width = 720, int height = 540) => new()
    {
        Text = title, ClientSize = new(width, height), StartPosition = FormStartPosition.CenterParent,
        MinimizeBox = false, MaximizeBox = false, Font = new("Microsoft YaHei UI", 10),
        ForeColor = Ink, BackColor = Paper, Padding = new(16)
    };
    public static void Open(string path, string? cwd = null)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = cwd ?? "" });
    }
    public static string? File(IWin32Window owner, string filter = "所有文件|*.*")
    {
        using var chooser = new OpenFileDialog { Filter = filter };
        return chooser.ShowDialog(owner) == DialogResult.OK ? chooser.FileName : null;
    }
    public static string? Folder(IWin32Window owner, string? current = null)
    {
        using var chooser = new FolderBrowserDialog { SelectedPath = current ?? "" };
        return chooser.ShowDialog(owner) == DialogResult.OK ? chooser.SelectedPath : null;
    }
    public static bool Confirm(IWin32Window owner, string text) =>
        MessageBox.Show(owner, text, "请确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    public static void Error(IWin32Window owner, string message) =>
        MessageBox.Show(owner, message, "模型管理器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    public static void Copy(string text) => Clipboard.SetText(text);
    public static TextBox TextArea(string text, bool readOnly = false) => new()
    {
        Text = text, ReadOnly = readOnly, Multiline = true, ScrollBars = ScrollBars.Both,
        WordWrap = false, Dock = DockStyle.Fill
    };
}

sealed class Editor : Form
{
    readonly Dictionary<string, TextBox> fields = [];
    readonly ComboBox backend = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 225 };
    readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535, Width = 100 };
    readonly ComboBox context = new() { Width = 124, AccessibleName = "上下文长度（token）" };
    readonly string initialContext;
    readonly Model original;
    public Model? Result { get; private set; }
    public bool ApplyNow { get; private set; }

    public Editor(Model model, Func<Model, int> next, Action<Model> validate)
    {
        original = model;
        initialContext = Deployments.ReadContext(model)?.ToString() ?? "";
        Text = model.Configured ? "运行配置" : "接入或编辑部署";
        ClientSize = new(830, 720);
        StartPosition = FormStartPosition.CenterParent;
        Font = new("Microsoft YaHei UI", 10);
        BackColor = Ui.Paper;
        Padding = new(16);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var form = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        form.ColumnStyles.Add(new(SizeType.Absolute, 150));
        form.ColumnStyles.Add(new(SizeType.Percent, 100));
        form.ColumnStyles.Add(new(SizeType.Absolute, 108));
        scroll.Controls.Add(form);
        var bar = Ui.Flow();
        bar.Dock = DockStyle.Bottom;
        void Commit(bool apply)
        {
            try
            {
                var candidate = Read();
                validate(candidate);
                if (apply) Deployments.Validate(candidate);
                Result = candidate;
                ApplyNow = apply;
                DialogResult = DialogResult.OK;
            }
            catch (Exception e) { Ui.Error(this, e.Message); }
        }
        bar.Controls.Add(Ui.Button("保存配置", () => Commit(false), true));
        bar.Controls.Add(Ui.Button("取消", Close));
        Controls.Add(scroll);
        Controls.Add(bar);
        void Row(string label, Control control, Button? action = null)
        {
            int row = form.RowCount++;
            form.RowStyles.Add(new(SizeType.AutoSize));
            form.Controls.Add(Ui.Label(label), 0, row);
            form.Controls.Add(control, 1, row);
            if (action != null) form.Controls.Add(action, 2, row);
        }
        void Field(string name, string value, int lines = 1, Func<string?>? browse = null)
        {
            var box = new TextBox { Text = value, Dock = DockStyle.Top, Multiline = lines > 1,
                Height = lines > 1 ? lines * 24 : 29, ScrollBars = lines > 1 ? ScrollBars.Vertical : ScrollBars.None };
            fields.Add(name, box);
            Row(name, box, browse == null ? null : Ui.Button("浏览…", () =>
            {
                if (browse() is string selected)
                {
                    box.Text = name == "权重和依赖路径" && box.Text.Length > 0 ? box.Text + "\r\n" + selected : selected;
                    if (name == "启动程序 / 脚本" && fields["工作目录"].Text.Length == 0)
                        fields["工作目录"].Text = Path.GetDirectoryName(selected);
                }
            }));
        }
        Field("显示名称", model.Name);
        backend.Items.AddRange(Deployments.Backends);
        backend.SelectedItem = model.Backend;
        Row("后端", backend);
        port.Value = model.Port;
        Row("下次启动端口", port, Ui.Button("选空闲端口", () => port.Value = next(model)));
        if (Runtime.Alive(model.Run)) Row("当前端口", Ui.Label(model.Run!.Port.ToString()));
        var contextRow = Ui.Flow();
        context.Items.AddRange(["8192", "16384", "32768", "65536", "131072", "262144", "524288", "1048576"]);
        context.Text = initialContext;
        contextRow.Controls.Add(context);
        var apply = Ui.Button("保存并应用", () => Commit(true), true);
        contextRow.Controls.Add(apply);
        contextRow.Controls.Add(Ui.Label(Runtime.Alive(model.Run) ? "应用会重启此模型" : "应用会启动此模型"));
        Row("上下文长度（token）", contextRow);
        void UpdateContextAvailability()
        {
            context.Enabled = apply.Enabled = Deployments.SupportsContext(backend.Text);
        }
        backend.SelectedIndexChanged += (_, _) => UpdateContextAvailability();
        UpdateContextAvailability();
        Field("接口模型名称", model.Identity);
        Field("自定义就绪路径", model.HealthPath);
        var script = ScriptFrom(model);
        Field("启动程序 / 脚本", script.Path, browse: () => Ui.File(this, "程序或脚本|*.exe;*.bat;*.cmd;*.ps1;*.py|所有文件|*.*"));
        Field("工作目录", model.Cwd, browse: () => Ui.Folder(this));
        Field("Strata 配置 JSON", model.Config, browse: () => Ui.File(this, "JSON 配置|*.json"));
        if (model.Config.Length == 0) fields["Strata 配置 JSON"].TextChanged += (_, _) =>
        {
            if (backend.SelectedItem is "Strata" or "PolyStrata" && File.Exists(fields["Strata 配置 JSON"].Text))
            {
                try
                {
                    string cfg = fields["Strata 配置 JSON"].Text;
                    string cwd = Path.GetDirectoryName(cfg)!;
                    var imported = new Model { Config = cfg, Cwd = cwd };
                    Deployments.ReadStrata(imported);
                    if (fields["工作目录"].Text.Length == 0) fields["工作目录"].Text = cwd;
                    if (fields["启动程序 / 脚本"].Text.Length == 0) fields["启动程序 / 脚本"].Text = Path.Combine(cwd, @".venv\Scripts\python.exe");
                    if (fields["接口模型名称"].Text.Length == 0) fields["接口模型名称"].Text = imported.Identity;
                    if (fields["启动参数"].Text.Length == 0) fields["启动参数"].Lines = imported.Args;
                    fields["权重和依赖路径"].Lines = fields["权重和依赖路径"].Lines.Concat(imported.Files.Select(a => a.Path))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
                catch (Exception e) { Ui.Error(this, e.Message); }
            }
        };
        Field("启动参数", string.Join("\r\n", script.Args), 4);
        Field("环境变量", string.Join("\r\n", model.Environment.Select(entry => $"{entry.Key}={entry.Value}")), 2);
        Field("权重和依赖路径", string.Join("\r\n", model.Files.Select(a => a.Path)), 4, () => Ui.File(this));
        Row("", new Label { Text = "每行一个参数或路径。以 {port} 引用端口，脚本也可读 MODEL_MANAGER_PORT。自定义脚本需要以前台方式等待后端。Ollama 独立实例需指定 OLLAMA_MODELS=模型存储目录。",
            Height = 59, Dock = DockStyle.Top, ForeColor = Ui.Ink });
    }

    static (string Path, string[] Args) ScriptFrom(Model m)
    {
        if (Path.GetFileName(m.Exe).Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) &&
            m.Args is ["-NoProfile", "-File", var script, .. var rest])
            return (script, rest);
        if (Path.GetFileName(m.Exe).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) &&
            m.Args is ["/d", "/c", "call", var batch, .. var tail])
            return (batch, tail);
        return (m.Exe, m.Args);
    }

    Model Read()
    {
        string Value(string key) => fields[key].Text.Trim().Trim('"');
        string[] Lines(string key) => fields[key].Lines.Select(l => l.Trim()).Where(l => l.Length != 0).ToArray();
        var m = Data.Clone(original);
        m.Name = Value("显示名称");
        m.Backend = backend.Text;
        if (!Deployments.SupportsContext(m.Backend)) m.ContextTokens = null;
        else if (context.Text.Trim() != initialContext)
        {
            string text = context.Text.Trim();
            if (text.Length == 0) m.ContextTokens = null;
            else
            {
                int unit = text.EndsWith('k') || text.EndsWith('K') ? 1024 : 1;
                if (unit == 1024) text = text[..^1];
                if (!int.TryParse(text, out int tokens) || tokens <= 0 || tokens > int.MaxValue / unit)
                    throw new IOException("上下文长度请输入正整数，例如 32768 或 32K。");
                m.ContextTokens = tokens * unit;
            }
        }
        m.Port = (int)port.Value;
        m.Identity = Value("接口模型名称");
        m.HealthPath = Value("自定义就绪路径");
        m.Exe = Value("启动程序 / 脚本");
        m.Cwd = Value("工作目录");
        m.Config = Value("Strata 配置 JSON");
        m.Args = Lines("启动参数");
        if (m.Name.Length == 0) throw new IOException("请输入显示名称。");
        if (m.Exe.Length > 0)
        {
            m.Exe = Path.GetFullPath(m.Exe);
            if (m.Cwd.Length == 0) m.Cwd = Path.GetDirectoryName(m.Exe)!;
        }
        if (m.Cwd.Length > 0) m.Cwd = Path.GetFullPath(m.Cwd);
        if (m.Config.Length > 0) m.Config = Path.GetFullPath(m.Config);
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in Lines("环境变量"))
        {
            int pos = line.IndexOf('=');
            if (pos <= 0) throw new IOException("环境变量格式为 名称=值。");
            environment[line[..pos].Trim()] = line[(pos + 1)..];
        }
        m.Environment = environment;
        string[] paths = Lines("权重和依赖路径").Select(p => Path.GetFullPath(p.Trim('"'))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        m.Files = paths.Select(path => original.Files.FirstOrDefault(a => Data.Same(a.Path, path)) ?? new Asset(path))
            .Concat(original.Files.Where(a => a.Managed && !paths.Contains(a.Path, StringComparer.OrdinalIgnoreCase))).ToList();
        switch (Path.GetExtension(m.Exe).ToLowerInvariant())
        {
            case ".ps1":
                m.Args = ["-NoProfile", "-File", m.Exe, ..m.Args];
                m.Exe = Path.Combine(System.Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                break;
            case ".bat":
            case ".cmd":
                m.Args = ["/d", "/c", "call", m.Exe, ..m.Args];
                m.Exe = Path.Combine(System.Environment.SystemDirectory, "cmd.exe");
                break;
            case ".py": throw new IOException("请在启动程序中选择 Python.exe，并把脚本完整路径填为第一行启动参数。");
        }
        if (m.Backend == "llama-server" && m.Exe.Length > 0 && !m.Args.Any(a => a.Contains("{port}")))
        {
            var args = m.Args.ToList();
            int index = args.FindIndex(arg => arg is "--port");
            if (index >= 0 && index + 1 < args.Count) args[index + 1] = "{port}";
            else args.AddRange(["--port", "{port}"]);
            m.Args = args.ToArray();
        }
        if (m.Strata && m.Args.Length == 0)
            m.Args = [@"serve\server.py", "--engine", "strata", "--host", "127.0.0.1", "--port", "{port}"];
        if (m.Backend != original.Backend || m.Exe != original.Exe || m.Cwd != original.Cwd
            || m.Config != original.Config || m.HealthPath != original.HealthPath || m.Identity != original.Identity
            || !m.Args.SequenceEqual(original.Args) || !m.Files.SequenceEqual(original.Files)
            || !m.Environment.OrderBy(x => x.Key).SequenceEqual(original.Environment.OrderBy(x => x.Key)))
            m.Verified = false;
        if (m.Run == null) m.Error = "";
        return m;
    }
}
