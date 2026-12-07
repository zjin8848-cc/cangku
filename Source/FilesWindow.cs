namespace ModelManager;

sealed partial class MainWindow
{
    static bool Weight(string path) => new[] { ".gguf", ".safetensors", ".onnx", ".bin", ".pt", ".pth" }
        .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    async Task Import(string[]? dropped = null)
    {
        if (dropped is [var draft] && Deployments.DsparkFile(draft))
        {
            await ChooseDraftTarget(draft);
            return;
        }
        using var dialog = Ui.Dialog("导入模型 · 预览移动文件", 910, 640);
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        var bar = Ui.Flow();
        var path = new TextBox { Width = 485, PlaceholderText = "粘贴完整文件或文件夹路径" };
        var choices = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
        var destinationName = new TextBox { Width = 300, PlaceholderText = "库内文件夹名称" };
        var footer = Ui.Flow();
        footer.Dock = DockStyle.Bottom;
        var progressText = new Label { Dock = DockStyle.Bottom, Height = 42, ForeColor = Ui.Ink };
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = NextPort(new Model()), Width = 100 };
        var reuse = new CheckBox { Text = "复用同名目录中的相同文件", AutoSize = true, Padding = new(0, 7, 0, 0) };
        var test = new CheckBox { Text = "匹配配置后试启动", Checked = true, AutoSize = true, Padding = new(0, 7, 0, 0) };
        var llama = new CheckBox { Text = "自动配置 GGUF", Checked = true, AutoSize = true, Padding = new(0, 7, 0, 0) };
        var visionReuse = new ComboBox { Width = 390, DropDownStyle = ComboBoxStyle.DropDownList };
        visionReuse.Items.Add("不共用视觉投影");
        foreach (string projector in catalog.Models.Where(m => m.DeletePending.Count == 0)
                     .SelectMany(m => m.Files).Select(file => file.Path)
                     .Where(IsVisionProjector).Where(File.Exists)
                     .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            visionReuse.Items.Add(projector);
        visionReuse.SelectedIndex = 0;
        var go = Ui.Button("确认移动并入库", () => { }, true);
        string? previousInput = null;
        string? sourceFolder = null;
        string[] Files() => choices.CheckedItems.Cast<string>().ToArray();
        string? SharedVision() => visionReuse.SelectedIndex > 0 ? visionReuse.SelectedItem?.ToString() : null;
        bool IsVisionProjector(string file) => Path.GetFileName(file).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(file).Equals(".gguf", StringComparison.OrdinalIgnoreCase);
        string[] Targets(string[] sources, string target) => sources.Select(s => Path.Combine(target,
            sourceFolder != null && Data.Under(s, sourceFolder) ? Path.GetRelativePath(sourceFolder, s) : Path.GetFileName(s))).ToArray();
        void Scan(string[] inputs)
        {
            try
            {
                var files = inputs.SelectMany(Models.Discover).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                string input = Path.GetFullPath(inputs[0].Trim().Trim('"'));
                choices.Items.Clear();
                bool folderInput = Directory.Exists(input);
                sourceFolder = folderInput && inputs.Length == 1 ? input : null;
                var primaries = files.Where(p => Weight(p) && !Path.GetFileName(p).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(p).StartsWith("mtp-", StringComparison.OrdinalIgnoreCase) && !Deployments.DsparkFile(p)).ToArray();
                string? first = folderInput ? primaries.FirstOrDefault() : files.FirstOrDefault();
                string? name = first == null ? null : Models.ModelName(first);
                foreach (string file in files)
                {
                    bool selected = !folderInput || (name != null &&
                        (Data.Same(Models.ModelName(file), name) || Path.GetFileName(file).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileName(file).StartsWith("mtp-", StringComparison.OrdinalIgnoreCase)) && Weight(file));
                    // Ambiguous folders leave companion files for explicit selection.
                    if (folderInput && primaries.Select(Models.ModelName).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()
                        && file != first) selected = name != null && Data.Same(Models.ModelName(file), name);
                    choices.Items.Add(file, selected);
                }
                destinationName.Text = name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(input));
                previousInput = path.Text;
                UpdatePreview();
            }
            catch (Exception e) { Ui.Error(dialog, e.Message); }
        }
        string Target()
        {
            string name = destinationName.Text.Trim();
            if (name.Length == 0 || name is "." or ".." || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("请输入有效的库内文件夹名称。");
            return Path.Combine(catalog.Library, name);
        }
        void UpdatePreview()
        {
            try
            {
                var sources = Files();
                string? sharedVision = SharedVision();
                var copySources = sources.Where(s => sharedVision == null || !IsVisionProjector(s)).ToArray();
                string target = Target();
                var targets = Targets(copySources, target);
                var configSources = copySources.Concat(sharedVision == null ? [] : [sharedVision]).ToArray();
                var configTargets = targets.Concat(sharedVision == null ? [] : [sharedVision]).ToArray();
                var missing = Models.MissingShards(copySources);
                var match = Models.MatchProfile(catalog.Models, configSources, configTargets)
                    ?? (llama.Checked ? Deployments.GenericLlama(configSources, configTargets) : null);
                progressText.Text = $"目标  {target}  ·  {copySources.Length} 个文件  ·  {Data.Size(copySources.Sum(Data.Bytes))}" +
                    (missing.Length != 0 ? $"\r\n缺少 {missing.Length} 个分片，开始前将列出文件名。"
                    : copySources is [var draft] && Deployments.DsparkFile(draft) ? "\r\n确认后选择对应的主模型。"
                    : $"\r\n{(match == null ? "入库后待配置" : "匹配配置  " + match.Name)}") +
                    (sharedVision == null ? "" : $"\r\n共用视觉投影  {Path.GetFileName(sharedVision)}（不重复复制，原文件会保留）") +
                    (Directory.Exists(target) ? "  ·  目标目录已存在，可复用相同文件或改名。" : "");
            }
            catch (Exception e) { progressText.Text = e.Message; }
        }
        path.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Scan([path.Text]); } };
        bar.Controls.Add(path);
        bar.Controls.Add(Ui.Button("读取路径", () => Scan([path.Text])));
        bar.Controls.Add(Ui.Button("选文件…", () => { if (Ui.File(dialog) is string file) { path.Text = file; Scan([file]); } }));
        bar.Controls.Add(Ui.Button("选文件夹…", () => { if (Ui.Folder(dialog) is string folder) { path.Text = folder; Scan([folder]); } }));
        header.Controls.Add(bar);
        var targetLine = Ui.Flow();
        targetLine.Controls.Add(Ui.Label("库内文件夹"));
        targetLine.Controls.Add(destinationName);
        targetLine.Controls.Add(Ui.Label("启动端口"));
        targetLine.Controls.Add(port);
        targetLine.Controls.Add(Ui.Button("选择空闲端口", () => port.Value = NextPort(new Model())));
        header.Controls.Add(targetLine);
        var visionLine = Ui.Flow();
        visionLine.Controls.Add(Ui.Label("图片多模态视觉投影"));
        visionLine.Controls.Add(visionReuse);
        visionLine.Controls.Add(Ui.Button("选择 mmproj…", () =>
        {
            if (Ui.File(dialog, "GGUF 视觉投影|mmproj*.gguf|所有 GGUF|*.gguf|所有文件|*.*") is not string file) return;
            if (!IsVisionProjector(file)) { Ui.Error(dialog, "请选择文件名以 mmproj 开头的 GGUF 视觉投影文件。"); return; }
            int index = visionReuse.Items.Cast<string>().ToList().FindIndex(path => Data.Same(path, file));
            if (index < 0) { visionReuse.Items.Add(file); index = visionReuse.Items.Count - 1; }
            visionReuse.SelectedIndex = index;
        }));
        header.Controls.Add(visionLine);
        header.Controls.Add(Ui.Label("勾选本次要移动的文件。列表显示源路径。"));
        choices.ItemCheck += (_, _) => dialog.BeginInvoke(() =>
        {
            UpdatePreview();
            go.Text = Files() is [var draft] && Deployments.DsparkFile(draft) ? "选择主模型" : "确认移动并入库";
        });
        destinationName.TextChanged += (_, _) => UpdatePreview();
        llama.CheckedChanged += (_, _) => UpdatePreview();
        visionReuse.SelectedIndexChanged += (_, _) => UpdatePreview();
        Model? completed = null;
        var stop = Ui.Button("取消", () => { if (importCancel is { } cancel) cancel.Cancel(); else dialog.Close(); });
        go.Click += async (_, _) =>
        {
            if (previousInput != path.Text) { Scan([path.Text]); return; }
            try
            {
                string[] sources = Files();
                if (sources.Length == 0) throw new IOException("请至少选一个文件。");
                string? sharedVision = SharedVision();
                if (sharedVision != null && (!IsVisionProjector(sharedVision) || !File.Exists(sharedVision)))
                    throw new IOException("共用的视觉投影文件不存在或不是有效的 mmproj GGUF：" + sharedVision);
                var copySources = sources.Where(s => sharedVision == null || !IsVisionProjector(s)).ToArray();
                if (copySources.Length == 0) throw new IOException("请至少选择一个模型权重文件。");
                if (copySources is [var draft] && Deployments.DsparkFile(draft))
                {
                    go.Enabled = false;
                    try { if (await ChooseDraftTarget(draft)) dialog.DialogResult = DialogResult.OK; }
                    finally { go.Enabled = true; }
                    return;
                }
                string target = Target();
                var missing = Models.MissingShards(copySources);
                if (missing.Length > 0) throw new IOException("缺少分片，源文件保留：\n" + string.Join("\n", missing));
                if (Directory.Exists(target) && !reuse.Checked) throw new IOException("目标已存在。请选择复用相同文件或改名。");
                if (copySources.Any(s => Referenced(s, null)))
                    throw new IOException("有文件已被库中部署引用。请从另一份下载副本导入，或使用现有条目。");
                var targets = Targets(copySources, target);
                if (targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != copySources.Length)
                    throw new IOException("所选文件映射到了同一个目标，请分别导入。");
                var configSources = copySources.Concat(sharedVision == null ? [] : [sharedVision]).ToArray();
                var configTargets = targets.Concat(sharedVision == null ? [] : [sharedVision]).ToArray();
                var model = Models.MatchProfile(catalog.Models, configSources, configTargets)
                    ?? (llama.Checked ? Deployments.GenericLlama(configSources, configTargets) : null)
                    ?? new Model { Files = configTargets.Select(p => new Asset(p, sharedVision == null || !Data.Same(p, sharedVision))).ToList() };
                if (sharedVision != null)
                    model.Files = model.Files.Where(file => !Data.Same(file.Path, sharedVision)).Append(new Asset(sharedVision)).ToList();
                model.Name = destinationName.Text.Trim();
                model.Port = (int)port.Value;
                model.AutoConfigureGguf = llama.Checked;
                CheckPort(model);
                bool useExisting = reuse.Checked && Directory.Exists(target);
                bool autostart = test.Checked;
                if (model.Strata)
                {
                    var profile = catalog.Models.First(p => Data.Same(p.Config, model.Config));
                    Deployments.RemapStrata(model, profile, configSources, configTargets);
                }
                if (sharedVision != null)
                {
                    Deployments.UseVisionProjector(model, sharedVision);
                    model.Files = model.Files.Where(file => !Data.Same(file.Path, sharedVision))
                        .Append(new Asset(sharedVision)).ToList();
                }
                using var cancel = new CancellationTokenSource();
                importCancel = cancel;
                go.Enabled = header.Enabled = choices.Enabled = reuse.Enabled = test.Enabled = llama.Enabled = visionReuse.Enabled = false;
                var copyProgress = new Progress<string>(s => progressText.Text = s);
                await Task.Run(() => Models.Copy(model, copySources, target, useExisting, cancel.Token, copyProgress, targets));
                // Registration commits before any source cleanup.
                catalog.Models.Add(model);
                try { Save(); }
                catch { catalog.Models.Remove(model); throw; }
                completed = model;
                await Cleanup(model, cancel.Token, new Progress<string>(s => progressText.Text = s));
                if (autostart && model.Configured && !cancel.IsCancellationRequested)
                {
                    try { await Start(model); }
                    catch (Exception e) { Ui.Error(dialog, "文件已入库。试启动失败：" + e.Message); }
                }
                dialog.DialogResult = DialogResult.OK;
            }
            catch (OperationCanceledException) { progressText.Text = completed == null ? "操作已取消，源文件已保留。" : "文件已入库，可从详情继续清理源文件。"; }
            catch (Exception e) { Ui.Error(dialog, e.Message); }
            finally
            {
                importCancel = null;
                go.Enabled = header.Enabled = choices.Enabled = reuse.Enabled = test.Enabled = llama.Enabled = visionReuse.Enabled = completed == null;
                if (completed != null) dialog.Close();
            }
        };
        footer.Controls.Add(reuse);
        footer.Controls.Add(test);
        footer.Controls.Add(llama);
        footer.Controls.Add(go);
        footer.Controls.Add(stop);
        dialog.Controls.Add(choices);
        dialog.Controls.Add(footer);
        dialog.Controls.Add(progressText);
        dialog.Controls.Add(header);
        dialog.AllowDrop = true;
        dialog.DragEnter += (_, e) => e.Effect = importCancel == null && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Move : DragDropEffects.None;
        dialog.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) { path.Text = files[0]; Scan(files); }
        };
        dialog.FormClosing += (_, e) => { if (importCancel is { } cancel) { e.Cancel = true; cancel.Cancel(); } };
        dialog.Shown += (_, _) => { if (dropped is { Length: > 0 }) { path.Text = dropped[0]; Scan(dropped); } };
        dialog.ShowDialog(this);
        if (completed != null)
        {
            notice.Text = "文件已入库。" + (completed.Cleanup.Count > 0 ? "可从详情重试清理源文件。" : "");
            Render(completed.Id);
        }
    }
    async Task Cleanup(Model m, CancellationToken cancel, IProgress<string>? progress = null)
    {
        foreach (var item in m.Cleanup.ToArray())
        {
            cancel.ThrowIfCancellationRequested();
            if (Referenced(item.Source, m)) { notice.Text = "源文件已被其他部署引用，已保留。"; continue; }
            progress?.Report("正在核对并清理源文件  " + item.Source);
            string? error = await Task.Run(() => Models.CleanSource(item, cancel), cancel);
            if (error != null) { notice.Text = error; continue; }
            m.Cleanup.Remove(item);
            Save();
        }
    }

    bool Referenced(string path, Model? except) => IsReferenced(catalog.Models, path, except);
    internal static bool IsReferenced(IEnumerable<Model> models, string path, Model? except)
    {
        var others = models.Where(m => m != except);
        return others.Any(other => other.Files.Any(f => Data.Same(f.Path, path) || Data.Under(path, f.Path) || Data.Under(f.Path, path))
            || Data.Same(other.Config, path) || Data.Same(other.Exe, path) ||
            other.Args.Any(a => Data.Same(a, path) || a.Contains("=" + path, StringComparison.OrdinalIgnoreCase)) ||
            other.Cleanup.Any(c => Data.Same(c.Source, path) || Data.Same(c.Target, path)));
    }

    Task Details(Model m)
    {
        bool canImportDraft = m.Backend == "llama-server" && m.DeletePending.Count == 0;
        using var dialog = Ui.Dialog(m.Name + " · 详情", canImportDraft ? 1040 : 900, 610);
        var report = new List<string> { $"后端  {m.Backend}", $"运行状态  {State(m)}", $"模型接口名称  {m.Identity}" };
        if (canImportDraft)
        {
            var draft = m.Args.Zip(m.Args.Skip(1)).FirstOrDefault(p => p.First == "--spec-draft-model").Second;
            report.Add($"加速模型  {(draft == null ? "未配置" : Path.GetFileName(draft))}");
        }
        if (HasLiveRun(m)) report.Add($"当前 API 地址  {Runtime.Url(m.Run!.Port)}/v1");
        report.Add($"{(m.Shared ? "共享服务" : "下次启动")} API 地址  {Runtime.Url(m.Port)}/v1");
        report.Add($"工作目录  {m.Cwd}");
        report.Add($"启动程序  {m.Exe}");
        if (m.Config.Length > 0) report.Add($"配置文件  {m.Config}");
        report.Add($"参数  {string.Join("  ", m.Args)}");
        report.Add("");
        report.AddRange(m.Files.Select(f => $"{(f.Managed ? "库内" : "原地")}  {f.Path}   {AssetSize(f.Path)}"));
        if (m.Cleanup.Count > 0)
        {
            report.Add("");
            report.AddRange(m.Cleanup.Select(c => "待清理源文件  " + c.Source));
        }
        if (m.DeletePending.Count > 0)
        {
            report.Add("");
            report.AddRange(m.DeletePending.Select(p => "待删除  " + p));
        }
        if (m.Error.Length > 0) report.Add(m.Error);
        var bar = Ui.Flow();
        bar.Dock = DockStyle.Bottom;
        Func<Task>? next = null;
        void Add(string label, Func<Task> action) => bar.Controls.Add(Ui.Button(label, () => { next = action; dialog.Close(); }));
        if (m.DeletePending.Count == 0)
        {
            if (HasLiveRun(m) || m.Shared && State(m) == "已就绪") Add(m.Shared ? "卸载当前模型" : "停止", () => Stop(m));
            else if (m.Configured) Add(m.Shared ? "加载模型" : "启动", () => Start(m));
            if (!m.Ollama && m.Run is Run run && State(m) == "已就绪")
                Add("打开网页", () => { Ui.Open(Runtime.Url(run.Port)); return Task.CompletedTask; });
            Add("编辑配置", () => Edit(m));
            if (m.Backend == "llama-server") Add("绑定 / 更换视觉投影", () => ConfigureVisionProjector(m));
            if (canImportDraft) Add("导入加速模型", () => ChooseDraft(m));
        }
        Add("复制下次启动 API", () => { CopyAddress(m.Port); return Task.CompletedTask; });
        if (m.Run != null || m.Error.Length > 0) Add("查看日志", () => Logs(m));
        if (m.Run is Run monitored) Add("打开终端", () => OpenMonitor(m, monitored));
        if (m.Cleanup.Count > 0) Add("重试清理源文件", async () =>
        {
            using var cancel = new CancellationTokenSource();
            importCancel = cancel;
            try { await Cleanup(m, cancel.Token, new Progress<string>(s => notice.Text = s)); }
            finally { importCancel = null; }
        });
        if (m.Cleanup.Count > 0) Add("保留剩余源文件", () =>
        {
            if (Ui.Confirm(this, "取消剩余的源文件清理？源文件和库内已校验的副本都将保留。"))
            {
                m.Cleanup.Clear();
                Save();
            }
            return Task.CompletedTask;
        });
        if (m.DeletePending.Count == 0) Add("移出列表", () => HideModel(m));
        if (!m.Ollama) Add(m.DeletePending.Count > 0 ? "继续卸载" : "卸载并删除文件", () => Delete(m));
        dialog.Controls.Add(Ui.TextArea(string.Join("\r\n", report), true));
        dialog.Controls.Add(bar);
        dialog.ShowDialog(this);
        return next?.Invoke() ?? Task.CompletedTask;
    }

    async Task ConfigureVisionProjector(Model model)
    {
        string? projector = Ui.File(this, "GGUF 视觉投影|mmproj*.gguf|所有 GGUF|*.gguf|所有文件|*.*");
        if (projector == null) return;
        if (!File.Exists(projector) || !Path.GetFileName(projector).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择已经下载完成的 mmproj*.gguf 文件。");

        var changed = Data.Clone(model);
        Deployments.UseVisionProjector(changed, Path.GetFullPath(projector));
        if (!changed.Files.Any(file => Data.Same(file.Path, projector)))
            changed.Files.Add(new Asset(Path.GetFullPath(projector)));
        SaveEdit(model, changed);

        if (!HasLiveRun(changed))
        {
            notice.Text = "视觉投影已绑定；下次启动 Qwen4 时生效。";
            return;
        }
        if (Ui.Confirm(this, "视觉投影已绑定。需要重启当前模型才会启用图片识别。现在停止并重新启动该模型吗？"))
        {
            await Stop(changed);
            await Start(changed);
        }
        else notice.Text = "视觉投影已绑定；当前运行实例仍使用旧参数，下次重启后生效。";
    }

    Task OpenMonitor(Model model, Run run)
    {
        if (Application.OpenForms.Cast<Form>().FirstOrDefault(form => Equals(form.Tag, run)) is Form existing)
        {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal;
            existing.Activate();
            return Task.CompletedTask;
        }
        var window = Ui.Dialog(model.Name + " · 终端监控", 960, 575);
        window.Tag = run;
        window.MaximizeBox = window.MinimizeBox = true;
        var header = new Label { Height = 36, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
        var output = Ui.TextArea("", true);
        output.BackColor = Color.FromArgb(24, 29, 36);
        output.ForeColor = Color.FromArgb(213, 232, 221);
        output.Font = new("Consolas", 10);
        window.Controls.Add(output);
        window.Controls.Add(header);
        var refresh = new System.Windows.Forms.Timer { Interval = 1250 };
        bool reading = false;
        async Task Update()
        {
            if (reading || window.IsDisposed) return;
            reading = true;
            try
            {
                var speed = Runtime.Alive(run) && run.Backend is "Strata" or "PolyStrata" or "llama-server"
                    ? await Runtime.OutputSpeed(run) : "—";
                if (window.IsDisposed) return;
                string state = Runtime.Alive(run) ? "运行中" : Runtime.Starting(run) ? "正在启动" : "已停止";
                header.Text = $"{state}    ·    端口 {run.Port}    ·    {speed}";
                var server = Runtime.Tail(Runtime.Log(run), 57000);
                var engine = Runtime.Tail(Runtime.EngineLog(run), 26000);
                var text = engine.Length > 0 ? server + "\r\n[引擎日志]\r\n" + engine : server;
                if (text.Length == 0) text = "等待运行日志…";
                if (output.Text == text) return;
                output.Text = text;
                output.SelectionStart = output.TextLength;
                output.ScrollToCaret();
            }
            finally { reading = false; }
        }
        refresh.Tick += async (_, _) => await Update();
        window.Shown += async (_, _) => { refresh.Start(); await Update(); };
        window.FormClosed += (_, _) => refresh.Dispose();
        window.Show(this);
        return Task.CompletedTask;
    }
    static string AssetSize(string path) => File.Exists(path) ? Data.Size(Data.Bytes(path)) :
        Directory.Exists(path) ? "目录" : "文件缺失";
    async Task HideModel(Model m)
    {
        if (!Ui.Confirm(this, $"将「{m.Name}」移出列表？可在工具页恢复。权重和运行环境会保留。")) return;
        if ((HasLiveRun(m) || m.Shared && State(m) == "已就绪") &&
            Ui.Confirm(this, "是否先停止选中的模型？选择「否」会保留运行。")) await Stop(m);
        m.Hidden = true;
        Save();
    }
    async Task Delete(Model m)
    {
        if (m.Cleanup.Count > 0) throw new IOException("请先处理未清理的导入源文件。");
        if (!HasLiveRun(m) && Runtime.Listeners(m.Run?.Port ?? m.Port).Length > 0)
            throw new IOException("该端口上有外部进程，请先确认部署已停止。");
        var files = (m.DeletePending.Count > 0 ? m.DeletePending.Select(p => new Asset(p, true)) : m.Files)
            .Where(f => File.Exists(f.Path) && (f.Managed || Weight(f.Path)) && !Data.Same(f.Path, m.Exe))
            .Where(f => !Referenced(f.Path, m)).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        using var dialog = Ui.Dialog("卸载并删除文件", 860, 510);
        var checklist = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
        foreach (var file in files) checklist.Items.Add($"{Data.Size(Data.Bytes(file.Path))}  {file.Path}", file.Managed);
        var footer = Ui.Flow();
        footer.Dock = DockStyle.Bottom;
        var size = Ui.Label("");
        void Update() => size.Text = "预计释放 " + Data.Size(checklist.CheckedIndices.Cast<int>().Sum(i => Data.Bytes(files[i].Path)));
        checklist.ItemCheck += (_, _) => dialog.BeginInvoke(Update);
        footer.Controls.Add(size);
        footer.Controls.Add(Ui.Button("确认卸载", () => dialog.DialogResult = DialogResult.OK, true));
        footer.Controls.Add(Ui.Button("取消", dialog.Close));
        dialog.Controls.Add(checklist);
        dialog.Controls.Add(footer);
        dialog.Controls.Add(new Label { Dock = DockStyle.Top, Height = 57, ForeColor = Ui.Ink,
            Text = "确认后停止该实例并删除勾选的文件。共享权重、公共后端和未勾选的文件会保留。" +
                (files.Length == 0 ? "\r\n当前没有可删除的文件，确认后移出条目。" : "") });
        dialog.Shown += (_, _) => Update();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (HasLiveRun(m)) await Stop(m);
        m.DeletePending = checklist.CheckedIndices.Cast<int>().Select(i => files[i].Path).ToList();
        Save();
        var errors = new List<string>();
        foreach (string path in m.DeletePending.ToArray())
        {
            try
            {
                Data.CheckPlain(path);
                if (!Referenced(path, m)) File.Delete(path);
                m.DeletePending.Remove(path);
                Save();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add(path + " · " + e.Message); }
        }
        if (errors.Count > 0)
        {
            status[m.Id] = "卸载待重试";
            throw new IOException("以下文件仍保留，可重试：\n" + string.Join("\n", errors));
        }
        catalog.Models.Remove(m);
        Save();
        notice.Text = "已卸载 " + m.Name;
    }
}


