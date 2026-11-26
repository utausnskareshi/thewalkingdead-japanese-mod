using System.Runtime.InteropServices;

namespace TwdJp.Core.Install;

/// <summary>
/// ドライブの空き容量の確認。
/// </summary>
public static class DiskSpace
{
    /// <summary>
    /// 指定したフォルダが実際にあるボリュームに、必要な空きがあるか確認する。足りなければ例外。空きを調べられないときは確認を省く。
    /// </summary>
    /// <param name="path">確認するフォルダ（存在するフォルダを渡す。このフォルダのあるボリュームの空きを調べる）。</param>
    /// <param name="requiredBytes">必要なバイト数。</param>
    /// <param name="what">用途の説明（メッセージ用。例: "一時フォルダのドライブ"）。</param>
    /// <remarks>
    /// 空きは GetDiskFreeSpaceExW にフォルダのフルパス（末尾に \）を渡して調べる。パスの字面のドライブ（C:\ など）ではなく、
    /// フォルダが実際にあるボリュームの空きになる（UNC のパス、ジャンクションやフォルダへのマウントの先でも正しい）。
    /// 以前は Path.GetPathRoot の根を DriveInfo に渡していたため、UNC の根（\\server\share）や \\?\ で始まるパスでは
    /// ArgumentException（英語のメッセージ）で日本語化できず、ジャンクションの先のフォルダでは字面のドライブの空きを見ていた（core_install-07）。
    /// 調べられないとき（フォルダが無い・読めない、Windows 以外）は確認を省いて返す。本当に足りなければ後の書き込みが IOException になり、
    /// 配置（<see cref="ModInstaller.Install"/>）は置いたファイルを消して止まり、GUI は一時フォルダを消すので、安全側に止まる。
    /// </remarks>
    /// <exception cref="IOException">空きが足りない場合（メッセージは日本語）。</exception>
    /// <exception cref="ArgumentException">パスとして不正な文字列の場合（Path.GetFullPath による）。</exception>
    public static void Ensure(string path, long requiredBytes, string what)
    {
        string folder = Path.GetFullPath(path);
        if (AvailableFreeBytes(folder) is not long free)
        {
            return;
        }
        if (free < requiredBytes)
        {
            throw new IOException(
                $"{what}（{folder}）の空き容量が不足しています。必要: {requiredBytes / (1024 * 1024):N0} MB / 空き: {free / (1024 * 1024):N0} MB");
        }
    }

    /// <summary>
    /// 生成に必要な作業領域の見積もり（フォント枠数 × 最大の書体ファイル × 2（作業用と出力用）＋ 余裕 200 MB）。
    /// </summary>
    public static long EstimateBuildBytes(int fontSlotCount, long largestFaceBytes) =>
        2L * fontSlotCount * (largestFaceBytes + 4096) + 200L * 1024 * 1024;

    /// <summary>
    /// フォルダが実際にあるボリュームの、呼び出し元が使える空きのバイト数（ディスクのクォータを含む。DriveInfo.AvailableFreeSpace と同じ値）。
    /// 調べられなければ null。
    /// </summary>
    private static long? AvailableFreeBytes(string folder)
    {
        // このツールは Windows でだけ動く（GUI は WinForms）。kernel32 の無い環境では調べずに確認を省く
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        // UNC のパスは末尾に \ が要る（ローカルのフォルダでも付けてよい）
        string directory = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return GetDiskFreeSpaceEx(directory, out ulong availableToCaller, out _, out _)
            ? (long)Math.Min(availableToCaller, long.MaxValue)
            : null;
    }

    /// <summary>
    /// 指定したフォルダのあるボリュームの空き容量（Win32 の GetDiskFreeSpaceExW）。シンボリックリンク・ジャンクションの先も、実際のボリュームを調べる。
    /// </summary>
    /// <remarks>
    /// LibraryImport（ソース生成）は AllowUnsafeBlocks の設定が要り、csproj を変えると NuGet の復元がやり直しになる（ネットワークに出る）ため、
    /// 実行時にマーシャリングする DllImport を使う。引数は文字列（UTF-16）と 64 ビットの整数だけなので、どちらでも動きは同じ。
    /// </remarks>
    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(
        string directoryName, out ulong freeBytesAvailableToCaller, out ulong totalNumberOfBytes, out ulong totalNumberOfFreeBytes);
}
