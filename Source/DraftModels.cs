namespace ModelManager;

sealed partial class MainWindow
{
    async Task ChooseDraft(Model model)
    {
        if (Ui.File(this, "DSpark GGUF (*.gguf)|*.gguf") is string path &&
            (!HasLiveRun(model) || Ui.Confirm(this, $"导入后将重启「{model.Name}」，是否继续？")))
            await AttachDraft(model, path);
    }

    async Task<bool> ChooseDraftTarget(string path)
    {
        using var dialog = Ui.Dialog("选择加速模型对应的主模型", 630, 420);
        var choices = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        choices.Controls.Add(Ui.Label(Path.GetFileName(path)));
        foreach (var model in catalog.Models.Where(m => !m.Hidden && m.Backend == "llama-server" && m.DeletePending.Count == 0))
            choices.Controls.Add(Ui.Button(model.Name, () =>
            {
                dialog.Tag = model;
                dialog.DialogResult = DialogResult.OK;
            }));
        dialog.Controls.Add(choices);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Tag is Model target &&
            (!HasLiveRun(target) || Ui.Confirm(this, $"导入后将重启「{target.Name}」，是否继续？")))
        {
            await AttachDraft(target, path);
            return true;
        }
        return false;
    }

    async Task AttachDraft(Model model, string path)
    {
        if (model.Backend != "llama-server" || model.DeletePending.Count > 0)
            throw new IOException("请选择一个可启动的 llama-server 主模型。");
        string source = Path.GetFullPath(path);
        Data.CheckPlain(source);
        if (!Data.Same(Path.GetExtension(source), ".gguf"))
            throw new IOException("请选择完整的 DSpark GGUF 文件。");
        string? primary = model.Args.Zip(model.Args.Skip(1)).FirstOrDefault(p => p.First is "--model" or "-m").Second;
        if (primary == null) throw new IOException("找不到主模型的 GGUF 路径，无法确认配对。");
        await Task.Run(() => DsparkMetadata.ValidatePair(Path.GetFullPath(primary, model.Cwd), source));
        if (model.Files.Any(f => Data.Same(f.Path, source)) &&
            !model.Args.Zip(model.Args.Skip(1)).Any(p => p.First == "--spec-draft-model" && Data.Same(p.Second, source)))
            throw new IOException("此文件已作为主模型或其他组件使用。");
        string destination = Path.Combine(catalog.Library, "DSpark", model.Id, Path.GetFileNameWithoutExtension(source));
        string target = Path.Combine(destination, Path.GetFileName(source));
        var changed = Data.Clone(model);
        var args = new List<string>();
        for (int i = 0; i < model.Args.Length; i++)
        {
            string arg = model.Args[i];
            if (arg is "--spec-type" or "--spec-draft-model" or "--model-draft" or "-md")
            {
                if (i + 1 < model.Args.Length) i++;
                continue;
            }
            args.Add(arg);
        }
        args.AddRange(Deployments.DsparkArgs(target));
        changed.Args = args.ToArray();
        if (!changed.Files.Any(f => Data.Same(f.Path, target))) changed.Files.Add(new Asset(target, true));
        if (!Data.Same(source, target))
        {
            var copy = new Model();
            using var cancel = new CancellationTokenSource();
            importCancel = cancel;
            try
            {
                await Task.Run(() => Models.Copy(copy, [source], destination, Directory.Exists(destination), cancel.Token,
                    new Progress<string>(message => notice.Text = message), [target]));
            }
            finally { importCancel = null; }
        }
        Deployments.Validate(changed);
        if (HasLiveRun(model)) await Stop(model);
        changed.Run = null;
        changed.Verified = false;
        SaveEdit(model, changed);
        await Start(changed);
        notice.Text = "已导入 DSpark，正在启动主模型和加速模型。";
    }
}
