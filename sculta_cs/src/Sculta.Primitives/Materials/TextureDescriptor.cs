using System;
using System.Collections.Immutable;

namespace Sculta.Primitives.Materials;

/// <summary>
/// Embedded glTF 2.0 texture image kept as encoded PNG or JPEG bytes (never decoded),
/// with optional sampler state (<c>0</c> means unset). Value-equated so material
/// deduplication works deterministically.
/// Port of <c>sculta-core/src/mesh.rs::Texture</c>.
/// </summary>
public sealed class TextureDescriptor : IEquatable<TextureDescriptor>
{
    public string Name { get; }
    /// <summary><c>image/png</c> or <c>image/jpeg</c>, the two formats allowed by glTF 2.0 core.</summary>
    public string MimeType { get; }
    public ImmutableArray<byte> Data { get; }
    public ushort MagFilter { get; }
    public ushort MinFilter { get; }
    public ushort WrapS { get; }
    public ushort WrapT { get; }

    public TextureDescriptor(
        string name,
        string mimeType,
        ImmutableArray<byte> data,
        ushort magFilter = 0,
        ushort minFilter = 0,
        ushort wrapS = 0,
        ushort wrapT = 0)
    {
        if (mimeType is not ("image/png" or "image/jpeg"))
        {
            throw new ArgumentException(
                $"Unsupported glTF core texture mime type '{mimeType}' (expected 'image/png' or 'image/jpeg').",
                nameof(mimeType));
        }

        if (data.IsDefaultOrEmpty)
        {
            throw new ArgumentException("Texture image data must not be empty.", nameof(data));
        }

        Name = name ?? string.Empty;
        MimeType = mimeType;
        Data = data;
        MagFilter = magFilter;
        MinFilter = minFilter;
        WrapS = wrapS;
        WrapT = wrapT;
    }

    public bool HasSampler => MagFilter != 0 || MinFilter != 0 || WrapS != 0 || WrapT != 0;

    public bool Equals(TextureDescriptor? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return MagFilter == other.MagFilter &&
               MinFilter == other.MinFilter &&
               WrapS == other.WrapS &&
               WrapT == other.WrapT &&
               string.Equals(Name, other.Name, StringComparison.Ordinal) &&
               string.Equals(MimeType, other.MimeType, StringComparison.Ordinal) &&
               Data.Length == other.Data.Length &&
               Data.AsSpan().SequenceEqual(other.Data.AsSpan());
    }

    public override bool Equals(object? obj) => Equals(obj as TextureDescriptor);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(MimeType, StringComparer.Ordinal);
        hash.Add(MagFilter);
        hash.Add(MinFilter);
        hash.Add(WrapS);
        hash.Add(WrapT);
        hash.Add(Data.Length);
        if (Data.Length > 0)
        {
            int step = System.Math.Max(1, Data.Length / 16);
            for (int i = 0; i < Data.Length; i += step)
            {
                hash.Add(Data[i]);
            }
        }

        return hash.ToHashCode();
    }

    public static bool operator ==(TextureDescriptor? left, TextureDescriptor? right) =>
        Equals(left, right);

    public static bool operator !=(TextureDescriptor? left, TextureDescriptor? right) =>
        !Equals(left, right);
}
