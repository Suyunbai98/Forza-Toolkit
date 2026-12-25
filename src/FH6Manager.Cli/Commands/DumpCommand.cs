using System.Buffers.Binary;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Save;
using FH6Manager.Core.Scan;

namespace FH6Manager.Cli.Commands;

internal static class DumpCommand
{
    public static int Run(string[] args)
    {
        var selector = CliSupport.CollectPositionals(args, ["--root"]).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(selector))
        {
            Console.Error.WriteLine("用法: dump <容器名或类型前缀>");
            return 1;
        }

        var location = CliSupport.ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var matches = Directory.EnumerateDirectories(location.ContainersRoot)
            .Select(Path.GetFileName)
            .Where(n => n is not null && (n.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                                          n.StartsWith(selector, StringComparison.OrdinalIgnoreCase)))
            .Select(n => n!)
            .OrderBy(n => n)
            .ToList();

        if (matches.Count == 0)
        {
            Console.Error.WriteLine($"没有匹配的容器: {selector}");
            return 1;
        }

        if (matches.Count > 1 && !args.Contains("--all"))
        {
            Console.Error.WriteLine($"匹配到 {matches.Count} 个容器，请写全名或加 --all：");
            foreach (var m in matches.Take(30)) Console.Error.WriteLine("  " + m);
            return 1;
        }

        foreach (var name in matches)
        {
            var container = SaveScanner.ReadContainer(Path.Combine(location.ContainersRoot, name));
            Console.WriteLine(new string('=', 78));
            Console.WriteLine(container.Name);
            Console.WriteLine($"  类型 {container.Kind}  车号 {container.Parsed.CarOrdinal?.ToString() ?? "-"}  槽位 {container.Parsed.Slot ?? "-"}  时间 {container.Parsed.CreatedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "-"}");
            Console.WriteLine($"  文件: {string.Join(", ", container.Files.Select(f => $"{f.Name}({f.Bytes})"))}");

            if (container.Header is { } header)
            {
                Console.WriteLine($"  header: format={header.Format} name=\"{header.DisplayName}\" author=\"{header.Author}\" date={header.CreatedAt:yyyy-MM-dd HH:mm:ss} guid={header.Guid}");
                if (header.Description is not null) Console.WriteLine($"          描述: {header.Description}");
                Console.WriteLine($"          解析 {header.ParsedBytes}/{header.Raw.Length} 字节, 剩余 {header.LeftoverBytes}  {(header.ParseError is null ? "" : "错误: " + header.ParseError)}");
            }

            if (container.PayloadFileName is { } payloadName)
            {
                var path = Path.Combine(container.DirectoryPath, payloadName);
                var bytes = File.ReadAllBytes(path);
                Console.WriteLine($"  载荷 {payloadName}  {bytes.Length} 字节  sha256={container.PayloadSha256}");

                if (container.Kind is ContainerKind.Livery or ContainerKind.BaseLivery or ContainerKind.SoulBoundLivery)
                    DumpLivery(bytes);
                else if (container.Kind == ContainerKind.Tuning)
                    DumpTuning(bytes);
                else
                    Console.WriteLine("  " + CliSupport.HexPreview(bytes, 32));
            }
        }

        return 0;
    }

    private static void DumpLivery(byte[] file)
    {
        if (!LiveryCodec.TryDecodeEnvelope(file, out var envelope, out var error))
        {
            Console.WriteLine($"  zlib 解包失败: {error}");
            Console.WriteLine("  " + CliSupport.HexPreview(file, 32));
            return;
        }

        Console.WriteLine($"  信封: 压缩 {envelope!.CompressedLength} -> 解压 {envelope.UncompressedLength}");
        var doc = LiveryCodec.Parse(envelope.Payload);
        Console.WriteLine($"  vlrc v{doc.Header.Version}  carOrdinal={doc.Header.CarOrdinal}  flags={doc.Header.Flags1}/{doc.Header.Flags2}  count={doc.Header.Count}");
        foreach (var tag in doc.Tags.Take(8))
            Console.WriteLine($"    [{tag.Tag}] offset={tag.Offset} value={tag.Value} gap={tag.GapToNext}");
        foreach (var warning in doc.Warnings) Console.WriteLine("    ! " + warning);
        Console.WriteLine("  " + CliSupport.HexPreview(envelope.Payload, 48));
    }

    private static void DumpTuning(byte[] data)
    {
        var doc = TuningCodec.Parse(data);
        Console.WriteLine($"  tuning v{doc.Version}.{doc.Variant} carOrdinal={doc.CarOrdinal} a={doc.A} b={doc.B} body={doc.BodyBytes}B");
        Console.WriteLine($"  -1(int32) 数量: {doc.NegativeOnes}   合理 float32 数量: {doc.PlausibleFloats}");
        foreach (var warning in doc.Warnings) Console.WriteLine("    ! " + warning);

        var ints = new List<string>();
        for (var o = TuningCodec.HeaderBytes; o + 4 <= Math.Min(data.Length, TuningCodec.HeaderBytes + 64); o += 4)
            ints.Add(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o)).ToString());
        Console.WriteLine("  前 16 个 int32: " + string.Join(", ", ints));
        Console.WriteLine("  " + CliSupport.HexPreview(data, 40));
    }
}
