using FH6Manager.Core.Codecs;
using FH6Manager.Core.Save;
using FH6Manager.Core.Scan;

namespace FH6Manager.Cli.Commands;

internal static class RoundTripCommand
{
    public static int Run(string[] args)
    {
        var typeIndex = Array.IndexOf(args, "--type");
        var type = typeIndex >= 0 && typeIndex + 1 < args.Length ? args[typeIndex + 1] : "All";

        var location = CliSupport.ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var pass = 0;
        var fail = 0;
        var skipped = 0;

        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot).OrderBy(d => d))
        {
            var name = Path.GetFileName(dir);
            var kind = ContainerName.Parse(name).Kind;

            if (type is not "All" && !kind.ToString().Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            if (kind is not (ContainerKind.Livery or ContainerKind.BaseLivery or ContainerKind.SoulBoundLivery or ContainerKind.Tuning))
            {
                skipped++;
                continue;
            }

            var container = SaveScanner.ReadContainer(dir, hash: false);
            if (container.PayloadFileName is null)
            {
                skipped++;
                continue;
            }

            var bytes = File.ReadAllBytes(Path.Combine(dir, container.PayloadFileName));

            try
            {
                if (kind == ContainerKind.Tuning)
                {
                    var doc = TuningCodec.Parse(bytes);
                    var ok = doc.Version == TuningCodec.ExpectedVersion && bytes.Length > TuningCodec.HeaderBytes;
                    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  ({bytes.Length}B, car {doc.CarOrdinal})");
                    if (ok) pass++; else fail++;
                    continue;
                }

                if (!LiveryCodec.TryDecodeEnvelope(bytes, out var envelope, out var decodeError))
                    throw new InvalidDataException(decodeError);

                var reencoded = LiveryCodec.EncodeEnvelope(envelope!.Payload);
                if (!LiveryCodec.TryDecodeEnvelope(reencoded, out var second, out var secondError))
                    throw new InvalidDataException("re-decode: " + secondError);

                var identical = envelope.Payload.AsSpan().SequenceEqual(second!.Payload);
                var consistent = envelope.Payload.Length == envelope.UncompressedLength;
                var doc2 = LiveryCodec.Parse(envelope.Payload);

                var good = identical && consistent;
                Console.WriteLine($"{(good ? "PASS" : "FAIL")}  {name}  {bytes.Length}B -> {envelope.Payload.Length}B  tags={doc2.Tags.Count}  re-encode {reencoded.Length}B");
                if (good) pass++; else fail++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL  {name}  {ex.Message}");
                fail++;
            }
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {pass}  失败 {fail}  跳过 {skipped}");
        return fail == 0 ? 0 : 1;
    }
}
