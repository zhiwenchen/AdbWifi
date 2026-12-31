using System.IO.Compression;

namespace AdbWifi.Core;

public sealed record ApkInstallProgress(string Path, int Index, int Count, bool Completed);

public static class ApkFiles
{
    public static IReadOnlyList<string> Validate(IEnumerable<string> paths)
    {
        var files = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) throw new IOException("请选择或拖入 APK 文件。");
        foreach (string file in files)
        {
            if (!string.Equals(Path.GetExtension(file), ".apk", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                throw new IOException("仅支持本机已有的 .apk 文件。");
            try
            {
                using var stream = File.OpenRead(file);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                if (archive.GetEntry("AndroidManifest.xml") is null) throw new InvalidDataException();
            }
            catch (InvalidDataException) { throw new IOException("不是有效的 APK 文件：" + Path.GetFileName(file)); }
        }
        return files;
    }
}

public sealed partial class ConnectionManager
{
    public async Task InstallApksAsync(Device target, string? expectedSerial, IEnumerable<string> paths,
        Action<ApkInstallProgress> progress, CancellationToken ct)
    {
        var files = ApkFiles.Validate(paths);
        await gate.WaitAsync(ct);
        try
        {
            var result = await adb.RunAsync(["devices", "-l"], ct);
            result.EnsureSuccess();
            if (!Parsing.Devices(result.Output).Any(d => d.Serial == target.Serial && d.State == "device"))
                throw new IOException("安装目标已离线或尚未授权，请重新连接后再试。");
            string identity = await Identity(target.Serial, ct);
            if (expectedSerial is not null && identity != expectedSerial)
                throw new IOException("安装目标的设备身份已变化，请重新选择设备。");
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (await Identity(target.Serial, ct) != identity) throw new IOException("安装过程中设备身份已变化，已停止安装。");
                progress(new(files[i], i + 1, files.Count, false));
                result = await adb.RunAsync(["-s", target.Serial, "install", "-r", "-t", files[i]], ct, 300);
                result.EnsureSuccess();
                if (!result.Output.Split('\n').Any(line => line.Trim().Equals("Success", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("ADB 未确认 APK 安装成功，请在手机上确认安装结果。" + Environment.NewLine + result.Output);
                progress(new(files[i], i + 1, files.Count, true));
                log($"APK 安装成功：{Path.GetFileName(files[i])} → {target.DisplayName}");
            }
        }
        finally { gate.Release(); }
    }
}
