using System.Buffers;

namespace FH6Manager.Core.IO;

/// <summary>
/// 带字节上限的流拷贝：超过 maxBytes 立即抛 InvalidDataException，防止 Zip Bomb / OOM / 磁盘耗尽。
/// 所有解压与预览路径统一走这里，不再使用无上限的 CopyTo。
/// </summary>
public static class BoundedStreamCopier
{
    public const int BufferSize = 80 * 1024;

    /// <summary>从 input 拷贝到 output；返回实际字节数，超过 maxBytes 立即中断。</summary>
    public static long Copy(
        Stream input,
        Stream output,
        long maxBytes,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long total = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = input.Read(buffer, 0, BufferSize);
                if (read <= 0) break;

                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException($"{description ?? "数据"}超过大小上限 {maxBytes} 字节");

                output.Write(buffer, 0, read);
            }

            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>异步分块拷贝（用于 HTTP 响应等异步流）；超过 maxBytes 立即中断。</summary>
    public static async Task<long> CopyAsync(
        Stream input,
        Stream output,
        long maxBytes,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long total = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;

                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException($"{description ?? "数据"}超过大小上限 {maxBytes} 字节");

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>把 input 全部读入内存（最多 maxBytes）；leaveOpen 为 false 时负责释放 input。</summary>
    public static byte[] ReadAll(
        Stream input,
        long maxBytes,
        string? description = null,
        CancellationToken cancellationToken = default,
        bool leaveOpen = false)
    {
        try
        {
            using var output = new MemoryStream();
            Copy(input, output, maxBytes, description, cancellationToken);
            return output.ToArray();
        }
        finally
        {
            if (!leaveOpen) input.Dispose();
        }
    }
}
