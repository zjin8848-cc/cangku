namespace ModelManager;

static class DsparkMetadata
{
    public static void ValidatePair(string primary, string draft)
    {
        var model = Read(primary);
        var accelerator = Read(draft);
        if (!accelerator.HasDsparkMetadata ||
            !(Data.Same(accelerator.Architecture, "dflash") || Data.Same(accelerator.Architecture, "dspark")) ||
            Data.Same(model.Architecture, "dflash") || Data.Same(model.Architecture, "dspark"))
            throw new IOException("所选文件未形成主模型和 DSpark 加速模型的配对。");
        if (!Data.Same(model.Name.Trim(), accelerator.Name.Trim()) ||
            !Data.Same(model.Version.Trim(), accelerator.Version.Trim()))
            throw new IOException($"GGUF 内部名称或版本不匹配。\n主模型：{model.Name}（{model.Version}）\n加速模型：{accelerator.Name}（{accelerator.Version}）");
    }

    static (string Architecture, string Name, string Version, bool HasDsparkMetadata) Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new BinaryReader(file);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("GGUF"u8) || reader.ReadUInt32() is not (2 or 3))
            throw new IOException("无法读取 GGUF 元数据：" + Path.GetFileName(path));
        reader.ReadUInt64(); // Tensor count.
        ulong entries = reader.ReadUInt64();
        if (entries > 65536) throw new IOException("GGUF 元数据条目过多。");
        string architecture = "", name = "", version = "";
        bool dspark = false;
        for (ulong i = 0; i < entries; i++)
        {
            string key = ReadText(reader);
            uint type = reader.ReadUInt32();
            if (type == 8 && key is "general.architecture" or "general.name" or "general.version")
            {
                string value = ReadText(reader);
                if (key == "general.architecture") architecture = value;
                else if (key == "general.name") name = value;
                else version = value;
            }
            else if (key is "dflash.has_markov_context" or "dflash.has_confidence_head" or "dspark.block_size")
            {
                dspark = true;
                SkipValues(reader, type, 1);
            }
            else if (type == 9)
            {
                uint elementType = reader.ReadUInt32();
                SkipValues(reader, elementType, reader.ReadUInt64());
            }
            else SkipValues(reader, type, 1);
        }
        if (string.IsNullOrWhiteSpace(architecture) || string.IsNullOrWhiteSpace(name))
            throw new IOException("GGUF 缺少用于确认配对的模型名称或架构：" + Path.GetFileName(path));
        return (architecture, name, version, dspark || Data.Same(architecture, "dspark"));
    }

    static string ReadText(BinaryReader reader)
    {
        ulong size = reader.ReadUInt64();
        if (size > 65536 || size > (ulong)(reader.BaseStream.Length - reader.BaseStream.Position))
            throw new IOException("GGUF 元数据字符串无效。");
        return System.Text.Encoding.UTF8.GetString(reader.ReadBytes((int)size));
    }

    static void SkipValues(BinaryReader reader, uint type, ulong count)
    {
        if (type == 8)
        {
            if (count > 2_000_000) throw new IOException("GGUF 元数据字符串数组过大。");
            for (ulong i = 0; i < count; i++) SkipBytes(reader.BaseStream, reader.ReadUInt64());
            return;
        }
        ulong width = type switch
        {
            0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8,
            _ => throw new IOException("GGUF 元数据类型无效。")
        };
        if (count > (ulong)(reader.BaseStream.Length - reader.BaseStream.Position) / width)
            throw new IOException("GGUF 文件不完整。");
        SkipBytes(reader.BaseStream, count * width);
    }

    static void SkipBytes(Stream stream, ulong bytes)
    {
        if (bytes > (ulong)(stream.Length - stream.Position)) throw new IOException("GGUF 文件不完整。");
        stream.Seek((long)bytes, SeekOrigin.Current);
    }
}
