// Embedded, offline B-to-C5 deltas. Keep rollback files in the same directory as each target.
using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

internal static class PrecenciaResources
{
    internal const string Script = "Script.pvf";
    internal const string Images = @"ImagePacks2\sprite_character_mage_effect_exticion.NPK";
    internal const string Before = ".bm-before-C5";
    internal const string BaseScript = "135CF9EDA14350E6A5F3831912E680E15D0C0295C4BE052BE5B95BE752315504";
    internal const string TrialScript = "F30404FA38654F02641DC60A7EC83C015C1BE5499805C81AD00475410817D8CE";
    internal const string BaseImages = "C08CE1A2641E53E89EEE1CE7AB809C02D7CD2455813FD8AFE9922BDCDC68FB32";
    internal const string TrialImages = "C9C092A8CC4236005B58726888446027A01687B562B604C5EFDE5006D3D8DF8F";

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    static void Copy(Stream source, Stream target, int length, byte[] buffer)
    {
        while (length > 0)
        {
            int n = source.Read(buffer, 0, Math.Min(length, buffer.Length));
            Check(n > 0, "资源差分不完整。");
            target.Write(buffer, 0, n);
            length -= n;
        }
    }

    static void Expand(string resource, string original, FileStream output,
                       string before, string after, long length)
    {
        using (var file = File.OpenRead(original))
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        using (var compressed = new DeflateStream(stream, CompressionMode.Decompress))
        using (var reader = new BinaryReader(compressed))
        {
            Check(reader.ReadUInt32() == 0x35434D42 &&
                  BitConverter.ToString(reader.ReadBytes(32)).Replace("-", "") == before &&
                  BitConverter.ToString(reader.ReadBytes(32)).Replace("-", "") == after,
                  "资源差分版本不符。");
            var buffer = new byte[65536];
            while (output.Length < length)
            {
                int offset = reader.ReadInt32(), copy = reader.ReadInt32(), insert = reader.ReadInt32();
                Check(offset >= 0 && copy >= 0 && insert >= 0 && (copy | insert) != 0 &&
                      (long)offset + copy <= file.Length && output.Length + copy + insert <= length,
                      "资源差分范围错误。");
                file.Position = offset;
                Copy(file, output, copy, buffer);
                Copy(compressed, output, insert, buffer);
            }
            Check(compressed.ReadByte() == -1, "资源差分有额外内容。");
        }
    }

    internal sealed class Change
    {
        readonly string path, baseline, trial, backup;
        readonly string delta;
        readonly long length;
        string staged, previous;
        bool prepared, installed;

        internal Change(string path, string backup, string baseline, string trial, string delta, long length)
        {
            this.path = path;
            this.backup = backup;
            this.baseline = baseline;
            this.trial = trial;
            this.delta = delta;
            this.length = length;
        }

        internal void Prepare(bool restore, string candidate)
        {
            Check(PrecenciaTrial.Hash(path) == (restore ? trial : baseline),
                  Path.GetFileName(path) + " 版本不匹配，未切换。");
            if (restore || (delta != null && File.Exists(backup)))
                Check(PrecenciaTrial.Hash(backup) == baseline,
                      "资源备份不配套，已保留原文件。");
            staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                prepared = true;
                if (restore || delta == null)
                {
                    using (var input = File.OpenRead(restore ? backup : candidate)) input.CopyTo(output);
                }
                else Expand(delta, path, output, baseline, trial, length);
                output.Flush(true);
            }
            Check(PrecenciaTrial.Hash(staged) == (restore ? baseline : trial), "候选文件校验失败。");
        }

        internal void Install(bool restore)
        {
            Check(PrecenciaTrial.Hash(path) == (restore ? trial : baseline), "文件已被其他程序替换。");
            previous = !restore && delta != null && !File.Exists(backup)
                ? backup : staged + ".previous";
            File.Replace(staged, path, previous);
            installed = true;
            Check(PrecenciaTrial.Hash(path) == (restore ? baseline : trial), "切换校验失败。");
        }

        internal void Rollback()
        {
            if (installed) File.Replace(previous, path, null);
        }

        internal void Cleanup(bool success, bool restore)
        {
            if (prepared && !installed) File.Delete(staged);
            if (!success) return;
            if (previous != backup) File.Delete(previous);
            if (restore) File.Delete(backup);
        }
    }

    internal static void Switch(string directory, string originalExe, string trialExe, string candidate,
                                bool restore, Action ensureClosed)
    {
        string pvf = Path.Combine(directory, Script), npk = Path.Combine(directory, Images);
        Check((File.GetAttributes(Path.GetDirectoryName(npk)) & FileAttributes.ReparsePoint) == 0,
              "请使用独立的 ImagePacks2 测试副本。");
        var changes = new[] {
            new Change(pvf, pvf + Before, BaseScript, TrialScript, "pvf", 473829148),
            new Change(npk, npk + Before, BaseImages, TrialImages, "npk", 43875746),
            new Change(Path.Combine(directory, "DNF.exe"), Path.Combine(directory, PrecenciaTrial.Original),
                       originalExe, trialExe, null, 0)
        };
        Apply(changes, candidate, restore, ensureClosed);
    }

    internal static void Apply(Change[] changes, string candidate, bool restore, Action ensureClosed)
    {
        bool success = false;
        try
        {
            foreach (var part in changes) part.Prepare(restore, candidate);
            ensureClosed();
            foreach (var part in changes) part.Install(restore);
            success = true;
        }
        catch
        {
            Exception failure = null;
            for (int i = changes.Length - 1; i >= 0; --i)
            {
                try { changes[i].Rollback(); }
                catch (Exception ex) { failure = ex; }
            }
            if (failure != null) throw new IOException("恢复失败，请勿启动。保留目录和备份。" + failure.Message, failure);
            throw;
        }
        finally
        {
            foreach (var part in changes) part.Cleanup(success, restore);
        }
    }
}
