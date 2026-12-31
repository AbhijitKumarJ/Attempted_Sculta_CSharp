using System;
using System.Globalization;
using System.IO;

namespace Sculta.IO.Importers;

public static class ImportLimits
{
    public const int MaxImportBytes = 32 * 1024 * 1024; // 32 MiB
    public const int MaxImportFaces = 200_000;
    public const int MaxGltfNodeDepth = 128;

    public static void ValidateByteLength(long byteLength, string formatLabel)
    {
        if (byteLength <= 0)
        {
            throw new InvalidDataException($"Cannot import empty {formatLabel} payload.");
        }

        if (byteLength > MaxImportBytes)
        {
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{formatLabel} payload size ({byteLength:N0} bytes) exceeds the {MaxImportBytes:N0}-byte (32 MiB) import limit."));
        }
    }

    public static void ValidateFaceCount(long faceCount, string formatLabel)
    {
        if (faceCount > MaxImportFaces)
        {
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{formatLabel} face count ({faceCount:N0}) exceeds the {MaxImportFaces:N0}-face import limit."));
        }
    }
}

