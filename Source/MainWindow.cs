namespace ModelManager;

sealed partial class MainWindow : Form
{
    readonly Catalog catalog;
    readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None };
    readonly TextBox search = new() { Width = 260, PlaceholderText = "搜索模型名称、后端或状态" };
    readonly ComboBox backend = new() { Width = 145, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox states = new() { Width = 158, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Label detail = Ui.Label("选择一个模型以管理运行状态。");
    readonly Label notice = Ui.Label("");
    readonly FlowLayoutPanel actions = Ui.Flow();
    readonly Dictionary<string, string> status = [];
    readonly Dictionary<string, string> speeds = [];
    readonly HashSet<string> openWhenReady = [];
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1200 };
    bool busy;
    bool polling;
    CancellationTokenSource? importCancel;

    public MainWindow(string? draftModelId = null, string? draftFile = null)
    {
        var existing = Data.Read<Catalog>(Data.Db);
        catalog = existing ?? new Catalog { Models = Deployments.Local().ToList() };
        int configured = 0;
        bool normalizedArgs = false;
        foreach (var model in catalog.Models)
        {
            if (Deployments.NormalizeLegacyLlamaArgs(model)) normalizedArgs = true;
            try { if (Deployments.ConfigureImportedGguf(model)) configured++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (configured > 0) notice.Text = $"已为 {configured} 个已入库的 GGUF 补齐 llama-server 配置。";
        if (normalizedArgs) notice.Text = "已修复旧版中合并保存的 llama-server 参数。";
        if (existing == null || configured > 0 || normalizedArgs) Save();
        Text = "本地模型管理器";
        Font = new("Microsoft YaHei UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(1160, 675);
        MinimumSize = new(860, 500);
        BackColor = Ui.Paper;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        Controls.Add(tabs);
        var library = new TabPage("模型库") { BackColor = Ui.Paper, Padding = new(20, 12, 20, 8) };
        tabs.TabPages.Add(library);
        var header = new Label { Text = "模型库", Font = new(Font.FontFamily, 22, FontStyle.Bold), ForeColor = Ui.Ink,
            Dock = DockStyle.Top, Height = 53, Padding = new(1, 5, 0, 0) };
        var toolbar = Ui.Flow();
        search.Margin = new(3, 7, 8, 3);
        toolbar.Controls.Add(search);
        toolbar.Controls.Add(Ui.Button("导入模型", () => Act(() => Import()), true));
        toolbar.Controls.Add(Ui.Button("接入已有部署", () => Act(Add)));
        var filters = Ui.Flow();
        backend.Items.AddRange(["全部后端", ..Deployments.Backends]);
        states.Items.AddRange(["全部状态", "已就绪", "正在加载", "未启动", "待配置", "启动失败", "已退出", "端口被占用", "共享", "卸载待重试"]);
        backend.SelectedIndex = states.SelectedIndex = 0;
        filters.Controls.Add(Ui.Label("筛选"));
        filters.Controls.Add(backend);
        filters.Controls.Add(states);
        foreach (var (label, width) in new (string, int)[]
                 { ("模型", 295), ("后端", 105), ("状态", 110), ("当前端口", 82), ("下次启动端口", 108),
                   ("推理进度与速度", 380) })
            list.Columns.Add(label, width);
        list.BackColor = Color.White;
        list.ForeColor = Ui.Ink;
        list.AllowDrop = true;
        list.DragEnter += (_, e) => e.Effect = !busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Move : DragDropEffects.None;
        list.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) Act(() => Import(paths));
        };
        list.DoubleClick += (_, _) => { if (Selected is Model m) Act(() => Details(m)); };
        list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && Selected is Model m) Act(() => Details(m)); };
        list.MouseClick += (_, e) =>
        {
            var hit = list.HitTest(e.Location);
            if (hit.Item?.Tag is Model m && hit.SubItem == hit.Item.SubItems[4] && !m.Shared)
                Act(() => Port(m));
            else if (hit.Item?.Tag is Model selected && hit.SubItem == hit.Item.SubItems[0])
                Act(() => Details(selected));
        };
        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1 };
        footer.Controls.Add(detail);
        footer.Controls.Add(actions);
        footer.Controls.Add(notice);
        library.Controls.Add(list);
        library.Controls.Add(footer);
        library.Controls.Add(filters);
        library.Controls.Add(toolbar);
        library.Controls.Add(header);
        var tools = new TabPage("工具") { BackColor = Ui.Paper, Padding = new(20) };
        var toolList = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        AddLlamaUpdater(toolList);
        foreach (var (name, path) in Deployments.Tools)
        {
            if (name == "Luker")
            {
                var controls = Ui.Flow();
                var start = Ui.Button("启动 / 打开 Luker", () => Act(() =>
                {
                    Ui.Open(path);
                    return Task.CompletedTask;
                }));
                start.Enabled = File.Exists(path);
                controls.Controls.Add(start);
                controls.Controls.Add(Ui.Button("关闭 Luker", () => Act(async () =>
                {
                    MessageBox.Show(this, await LukerService.Stop(), "Luker");
                })));
                toolList.Controls.Add(controls);
                toolList.Controls.Add(Ui.Label(path));
                continue;
            }

            var tool = Ui.Button("打开 " + name, () => Act(() =>
            {
                Ui.Open(path, Path.GetExtension(path) == ".lnk" ? null : Path.GetDirectoryName(path));
                return Task.CompletedTask;
            }));
            tool.Enabled = File.Exists(path);
            toolList.Controls.Add(tool);
            toolList.Controls.Add(Ui.Label(path));
        }
        toolList.Controls.Add(Ui.Button("更改模型库位置", () => Act(ChangeLibrary)));
        toolList.Controls.Add(Ui.Button("打开管理器数据目录", () => Act(() => { Ui.Open(Data.Home); return Task.CompletedTask; })));
        toolList.Controls.Add(Ui.Button("恢复移出列表的部署", () => Act(Restore)));
        tools.Controls.Add(toolList);
        tabs.TabPages.Add(tools);
        search.TextChanged += (_, _) => Render();
        backend.SelectedIndexChanged += (_, _) => Render();
        states.SelectedIndexChanged += (_, _) => Render();
        list.SelectedIndexChanged += (_, _) => RefreshActions();
        timer.Tick += async (_, _) => await Poll();
        Shown += (_, _) =>
        {
            Render(draftModelId ?? catalog.Models.Where(m => !m.Hidden).MinBy(m => m.Port)?.Id);
            timer.Start();
            if (draftModelId != null && draftFile != null)
                Act(() => AttachDraft(catalog.Models.Single(m => m.Id == draftModelId && !m.Hidden), draftFile));
            else _ = Poll();
        };
        FormClosing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            if (importCancel != null) importCancel.Cancel();
            notice.Text = "正在保存操作结果，请稍后关闭。";
        };
    }

    Model? Selected => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as Model : null;
    void Save() => Data.Write(Data.Db, catalog);
    async void Act(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        try { await operation(); }
        catch (OperationCanceledException) { notice.Text = "操作已取消。"; }
        catch (Exception e) { Ui.Error(this, e.Message); }
        finally
        {
            busy = false;
            if (!IsDisposed) { Render(); _ = Poll(); }
        }
    }

    async Task Poll()
    {
        if (polling || busy || IsDisposed) return;
        polling = true;
        try
        {
            var models = catalog.Models.Where(m => !m.Hidden).ToArray();
            var snapshot = models.Select(m => (Model: m, Run: m.Run, Port: m.Port, Task: ReadStatus(m))).ToArray();
            await Task.WhenAll(snapshot.Select(s => s.Task));
            if (IsDisposed || busy) return;
            bool changed = false;
            bool verified = false;
            foreach (var entry in snapshot)
            {
                var m = entry.Model;
                if (!catalog.Models.Contains(m) || m.Run != entry.Run || m.Port != entry.Port) continue;
                var (value, speed) = entry.Task.Result;
                speeds[m.Id] = speed;
                if (value == "未启动" && Runtime.Listeners(m.Port).Length > 0) value = "端口被占用";
                if (status.GetValueOrDefault(m.Id) != value) { status[m.Id] = value; changed = true; }
                if (entry.Run is Run run && value is "已就绪" or "启动失败" or "已退出 · 查看日志" or "模型身份不符"
                    && openWhenReady.Remove(run.Id) && value == "已就绪")
                {
                    try { Ui.Open(Runtime.Url(run.Port)); }
                    catch (Exception e) { notice.Text = "模型已就绪，无法自动打开网页：" + e.Message; }
                }
                if (value == "已就绪" && !m.Verified && !m.Ollama)
                {
                    m.Verified = true;
                    verified = true;
                }
            }
            if (verified) Save();
            if (changed) Render();
            else foreach (ListViewItem row in list.Items)
                if (row.Tag is Model model && row.SubItems[5].Text != Speed(model))
                    row.SubItems[5].Text = Speed(model);
        }
        catch (Exception e) { notice.Text = e.Message; }
        finally { polling = false; }
    }
    static async Task<(string State, string Speed)> ReadStatus(Model model)
    {
        var run = model.Run;
        string state = await Runtime.Status(model);
        return (state, state == "已就绪" && run != null && (model.Strata || model.Backend == "llama-server")
            ? await Runtime.OutputSpeed(run) : "—");
    }
    string Speed(Model model) => State(model) == "已就绪" ? speeds.GetValueOrDefault(model.Id, "—") : "—";
    string State(Model m) => status.GetValueOrDefault(m.Id, m.Configured ? "未启动" : "待配置");
    void Render(string? select = null)
    {
        var selected = select ?? Selected?.Id;
        string query = search.Text.Trim();
        string stateFilter = states.Text;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var m in catalog.Models.Where(m => !m.Hidden).OrderBy(m => m.Port).ThenBy(m => m.Name))
            {
                string state = State(m);
                if (backend.SelectedIndex > 0 && m.Backend != backend.Text ||
                    states.SelectedIndex > 0 && !state.Contains(stateFilter, StringComparison.OrdinalIgnoreCase) ||
                    query.Length > 0 && !$"{m.Name} {m.Backend} {state}".Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                bool active = Runtime.Alive(m.Run) || Runtime.Starting(m.Run);
                string current = m.Shared ? $"{m.Port} · 共享" : active ? m.Run!.Port.ToString() : "—";
                var row = new ListViewItem([m.Name, m.Backend, state, current, m.Shared ? "—" : $"{m.Port}  ✎", Speed(m)]) { Tag = m };
                list.Items.Add(row);
                row.Selected = selected == m.Id;
            }
        }
        finally { list.EndUpdate(); }
        RefreshActions();
    }
    void RefreshActions()
    {
        foreach (Control control in actions.Controls.Cast<Control>().ToArray()) control.Dispose();
        if (Selected is not Model m)
        {
            detail.Text = $"模型库位置  {catalog.Library}";
            return;
        }
        bool active = Runtime.Alive(m.Run) || Runtime.Starting(m.Run);
        int port = active ? m.Run!.Port : m.Port;
        detail.Text = $"{m.Name}  ·  {State(m)}  ·  {Runtime.Url(port)}/v1" +
            (m.Args.Contains("draft-dspark") ? "  ·  DSpark" : "") +
            (m.Cleanup.Count > 0 ? $"  ·  {m.Cleanup.Count} 个源文件待清理" : "");
        void Add(string label, Func<Task> action, bool primary = false) => actions.Controls.Add(Ui.Button(label, () => Act(action), primary));
        if (m.DeletePending.Count > 0)
        {
            Add("继续卸载", () => Delete(m), true);
            Add("详情", () => Details(m));
            return;
        }
        if (!active && m.Configured && (!m.Shared || State(m) != "已就绪")) Add(m.Shared ? "加载模型" : "启动", () => Start(m), true);
        if (active || m.Shared && State(m) == "已就绪") Add(m.Shared ? "卸载当前模型" : "停止", () => Stop(m));
        if (State(m) == "已就绪" || m.Shared && State(m).StartsWith("共享服务可用"))
        {
            if (!m.Ollama) Add("打开网页", () => { Ui.Open(Runtime.Url(port)); return Task.CompletedTask; });
            Add("复制 API", () => { CopyAddress(port); return Task.CompletedTask; });
        }
        if (m.Run != null || m.Error.Length > 0) Add("查看日志", () => Logs(m));
        if (m.Run is Run monitored) Add("打开终端", () => OpenMonitor(m, monitored));
        Add(m.Shared ? "创建独立服务" : "改端口", () => Port(m));
        Add("编辑", () => Edit(m));
        Add("详情", () => Details(m));
    }
    void CopyAddress(int port)
    {
        Ui.Copy(Runtime.Url(port) + "/v1");
        notice.Text = "已复制 API 地址。在酒馆等外部客户端中更新为 " + Runtime.Url(port) + "/v1";
    }

    int NextPort(Model except) => Enumerable.Range(8081, 65536 - 8081).First(p =>
        catalog.Models.All(m => m.Id == except.Id || m.Port != p) && Runtime.Conflict(p) == null);
    void CheckPort(Model m)
    {
        var other = catalog.Models.FirstOrDefault(x => x.Id != m.Id && x.Port == m.Port && !(m.Shared && x.Shared));
        if (other != null) throw new IOException($"端口 {m.Port} 已为「{other.Name}」预留，请选择空闲端口。");
        if (m.Shared || m.Run?.Port == m.Port && Runtime.Alive(m.Run)) return;
        if (Runtime.Conflict(m.Port) is string conflict) throw new IOException(conflict);
    }
    bool HasLiveRun(Model m) => Runtime.Alive(m.Run) || Runtime.Starting(m.Run);
    void SaveEdit(Model initial, Model changed)
    {
        int index = catalog.Models.IndexOf(initial);
        if (index >= 0) catalog.Models[index] = changed;
        else catalog.Models.Add(changed);
        Save();
        status.Remove(changed.Id);
        Render(changed.Id);
    }
    Task Add()
    {
        using var dialog = Ui.Dialog("接入已有部署", 640, 400);
        var container = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        container.Controls.Add(Ui.Label("接入的部署继续使用原位置，可编辑启动程序、参数和环境。"));
        foreach (var item in Deployments.Local().Where(m => !catalog.Models.Any(x => x.Id == m.Id)))
            container.Controls.Add(Ui.Button("接入 " + item.Name, () => { dialog.Tag = item; dialog.DialogResult = DialogResult.OK; }));
        container.Controls.Add(Ui.Button("手动接入 Strata、llama-server、Ollama 或脚本", () =>
        {
            var model = new Model();
            model.Port = NextPort(model);
            dialog.Tag = model;
            dialog.DialogResult = DialogResult.OK;
        }, true));
        dialog.Controls.Add(container);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Tag is Model model) return Edit(model);
        return Task.CompletedTask;
    }
    async Task Edit(Model m)
    {
        if (m.DeletePending.Count > 0) throw new IOException("请先完成卸载。");
        using var editor = new Editor(m, NextPort, candidate =>
        {
            if (HasLiveRun(m) && (!Data.Same(m.Backend, candidate.Backend) || !m.Args.SequenceEqual(candidate.Args) ||
                m.Exe != candidate.Exe || m.Cwd != candidate.Cwd || m.Config != candidate.Config
                || m.Identity != candidate.Identity || m.HealthPath != candidate.HealthPath
                || !m.Environment.OrderBy(x => x.Key).SequenceEqual(candidate.Environment.OrderBy(x => x.Key))
                || !m.Files.SequenceEqual(candidate.Files)))
                throw new IOException("请先停止当前实例，再改动运行环境、权重引用或启动参数。");
            if (candidate.Port != m.Port || candidate.Shared != m.Shared || !catalog.Models.Contains(m)) CheckPort(candidate);
        });
        if (editor.ShowDialog(this) == DialogResult.OK && editor.Result is Model changed)
        {
            if (editor.ApplyNow) CheckPort(changed);
            SaveEdit(m, changed);
            if (editor.ApplyNow)
            {
                if (HasLiveRun(changed)) await Stop(changed);
                await Start(changed);
            }
            else if (changed.Port != m.Port && HasLiveRun(changed) &&
                Ui.Confirm(this, $"当前端口 {changed.Run!.Port}，下次启动端口 {changed.Port}。现在重启此实例？"))
            {
                await Stop(changed);
                await Start(changed);
            }
        }
    }

    async Task Port(Model m)
    {
        if (m.Shared)
        {
            var separate = Data.Clone(m);
            separate.Id = Guid.NewGuid().ToString("N");
            separate.Backend = "Ollama 独立";
            separate.Name += "（独立）";
            separate.Port = NextPort(separate);
            separate.Files = [];
            separate.Run = null;
            separate.Exe = File.Exists(@"D:\Ollama\ollama.exe") ? @"D:\Ollama\ollama.exe" : "";
            separate.Cwd = Path.GetDirectoryName(separate.Exe) ?? "";
            var root = System.Environment.GetEnvironmentVariable("OLLAMA_MODELS") ??
                Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), @".ollama\models");
            separate.Environment["OLLAMA_MODELS"] = root;
            await Edit(separate);
            return;
        }
        using var dialog = Ui.Dialog("修改端口", 600, 220);
        var flow = Ui.Flow();
        var value = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = m.Port, Width = 110 };
        var current = HasLiveRun(m) ? $"当前端口 {m.Run!.Port}，运行中的连接继续使用当前端口。" : "下次启动使用填写的端口。";
        flow.Controls.Add(new Label { Text = current, Width = 550, Height = 35 });
        flow.Controls.Add(Ui.Label("下次启动端口"));
        flow.Controls.Add(value);
        flow.Controls.Add(Ui.Button("选择空闲端口", () => value.Value = NextPort(m)));
        flow.Controls.Add(Ui.Button("保存", () =>
        {
            try
            {
                int previous = m.Port;
                m.Port = (int)value.Value;
                try { CheckPort(m); Save(); }
                catch { m.Port = previous; throw; }
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception e) { Ui.Error(dialog, e.Message); }
        }, true));
        dialog.Controls.Add(flow);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            notice.Text = "下次启动地址  " + Runtime.Url(m.Port) + "/v1";
            if (HasLiveRun(m) && m.Run!.Port != m.Port && Ui.Confirm(this, "立即按新端口重启此实例？"))
            {
                await Stop(m);
                await Start(m);
            }
        }
    }
    async Task Start(Model m)
    {
        if (HasLiveRun(m)) { Render(m.Id); notice.Text = "已定位到正在运行的实例。"; return; }
        try
        {
            if (m.DeletePending.Count > 0) throw new IOException("请先完成卸载。");
            Deployments.Validate(m);
            if (m.Shared) { await Runtime.OllamaModel(m.Port, m.Identity, true); return; }
            CheckPort(m);
            var run = new Run(Guid.NewGuid().ToString("N"), m.Port, m.Identity, m.Backend, DateTime.UtcNow);
            m.Run = run;
            m.Error = "";
            Save();
            Runtime.Start(m, run);
            if (m.Strata) openWhenReady.Add(run.Id);
            status[m.Id] = "正在加载";
            Render(m.Id);
        }
        catch (Exception e)
        {
            m.Error = e.Message;
            status[m.Id] = "启动失败";
            Save();
            throw;
        }
    }
    async Task Stop(Model m)
    {
        if (m.Shared)
        {
            await Runtime.OllamaModel(m.Port, m.Identity, false);
            return;
        }
        if (m.Run is Run run)
        {
            await Runtime.Stop(run);
            openWhenReady.Remove(run.Id);
        }
        // Keep the log reference after an intentional stop.
        if (m.Run is Run stopped)
            Data.Write(Runtime.ExitPath(stopped), new ExitInfo(0, "手动停止"));
        m.Error = "";
        status[m.Id] = "未启动";
        Save();
    }

    Task Logs(Model m)
    {
        using var dialog = Ui.Dialog(m.Name + " · 运行日志", 900, 600);
        var text = Ui.TextArea("", true);
        var bar = Ui.Flow();
        void Read()
        {
            var lines = new List<string>();
            if (m.Error.Length > 0) lines.Add(m.Error);
            if (m.Run is Run run)
            {
                var exit = Data.Read<ExitInfo>(Runtime.ExitPath(run));
                if (exit != null) lines.Add(exit.Reason);
                foreach (string file in new[] { Runtime.Log(run), Runtime.EngineLog(run) }.Where(File.Exists))
                {
                    using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    stream.Position = Math.Max(0, stream.Length - 192000);
                    using var reader = new StreamReader(stream);
                    lines.Add(file);
                    lines.Add(reader.ReadToEnd());
                }
            }
            text.Text = lines.Count == 0 ? "暂无日志。" : string.Join("\r\n", lines);
            text.SelectionStart = text.TextLength;
            text.ScrollToCaret();
        }
        bar.Controls.Add(Ui.Button("刷新", Read));
        if (m.Run is Run record) bar.Controls.Add(Ui.Button("打开日志目录", () => Ui.Open(Data.RunDir(record.Id))));
        dialog.Controls.Add(text);
        dialog.Controls.Add(bar);
        Read();
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
    Task ChangeLibrary()
    {
        if (Ui.Folder(this, catalog.Library) is string folder)
        {
            Data.CheckPlain(folder);
            catalog.Library = Path.GetFullPath(folder);
            Save();
            notice.Text = "新导入的模型将放入 " + catalog.Library;
        }
        return Task.CompletedTask;
    }
    Task Restore()
    {
        using var dialog = Ui.Dialog("恢复部署", 600, 400);
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        foreach (var m in catalog.Models.Where(m => m.Hidden))
            flow.Controls.Add(Ui.Button("恢复 " + m.Name, () =>
            {
                m.Hidden = false;
                Save();
                dialog.Close();
                Render(m.Id);
            }));
        if (flow.Controls.Count == 0) flow.Controls.Add(Ui.Label("没有已移出列表的部署。"));
        dialog.Controls.Add(flow);
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
}

