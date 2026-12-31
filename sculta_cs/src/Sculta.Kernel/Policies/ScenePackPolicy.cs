using System;
using System.Runtime.CompilerServices;

namespace Sculta.Kernel.Policies;

/// <summary>
/// Static signed-nibble int4 multilayer perceptron (12 -> 8 -> 4) selecting the
/// scene packing regime for the glTF exporter. Zero heap allocation, zero
/// external dependencies, and bit-exact across x86, ARM, and WASM.
/// </summary>
public static class ScenePackPolicy
{
    // Layer 1: 8 hidden units x 12 inputs = 96 signed int4 weights = 48 packed bytes
    // (high nibble = even index, low nibble = odd index).
    private static ReadOnlySpan<byte> PackW1 =>
    [
        // h0: +7*f0 - 4*f1
        0x7C, 0x00, 0x00, 0x00, 0x00, 0x00,
        // h1: -6*f0 + 6*f1 + 1*f8
        0xA6, 0x00, 0x00, 0x00, 0x10, 0x00,
        // h2: +5*f2 + 6*f9 - 7*f10
        0x00, 0x50, 0x00, 0x00, 0x06, 0x90,
        // h3: +4*f3 + 2*f4 + 4*f9 - 7*f10
        0x00, 0x04, 0x20, 0x00, 0x04, 0x90,
        // h4: +4*f3 + 5*f6 + 4*f9 - 7*f10
        0x00, 0x04, 0x00, 0x50, 0x04, 0x90,
        // h5: +3*f3 + 4*f7 + 3*f9 - 7*f10
        0x00, 0x03, 0x00, 0x04, 0x03, 0x90,
        // h6: +7*f10 - 2*f0
        0xE0, 0x00, 0x00, 0x00, 0x00, 0x70,
        // h7: +2*f2 + 2*f4 - 1*f5 + 3*f9 - 6*f10
        0x00, 0x20, 0x2F, 0x00, 0x03, 0xA0
    ];

    private static ReadOnlySpan<int> PackB1 => [-16, -8, -96, -96, -128, -96, -16, -64];

    // Layer 2: 4 arms x 8 hidden units = 32 signed int4 weights = 16 packed bytes.
    private static ReadOnlySpan<byte> PackW2 =>
    [
        // Arm 0: Standalone
        0x7B, 0xDD, 0xDD, 0x0E,
        // Arm 1: DataInstance
        0xA6, 0xEF, 0xFF, 0x6F,
        // Arm 2: GpuInstance
        0x91, 0x74, 0xCD, 0x93,
        // Arm 3: GpuInstanceSpatialCells
        0x91, 0x33, 0x75, 0x91
    ];

    private static ReadOnlySpan<int> PackB2 => [0, 8, -4, -12];

    public static ScenePackStrategy Choose(in ClusterPackFeatures f)
    {
        int n = f.InstanceCount;
        if (n <= 1)
        {
            return ScenePackStrategy.Standalone;
        }

        double spread = double.IsFinite(f.SpatialSpreadRatio) ? System.Math.Max(f.SpatialSpreadRatio, 0.0) : 0.0;
        double grpFrac = double.IsFinite(f.SameGroupFraction) ? System.Math.Clamp(f.SameGroupFraction, 0.0, 1.0) : 0.0;
        int logN = (int)System.Math.Clamp(
            System.Math.Round(System.Math.Log2(n) * 2.0, MidpointRounding.AwayFromZero),
            0.0,
            16.0);

        Span<int> x = stackalloc int[12]
        {
            n <= 1 ? 16 : 0,
            n >= 2 ? 16 : 0,
            n >= 4 ? 16 : 0,
            n >= 16 ? 16 : 0,
            logN,
            f.FacesPerInstance >= 8 ? 16 : 4,
            spread >= 8.0 ? 16 : 0,
            spread >= 20.0 ? 16 : 0,
            (int)System.Math.Round(grpFrac * 16.0, MidpointRounding.AwayFromZero),
            f.AllowGpuInstancing ? 16 : 0,
            f.PreserveNodeNames ? 16 : 0,
            f.HasNonUniformScale ? 16 : 0
        };

        ReadOnlySpan<byte> w1 = PackW1;
        ReadOnlySpan<int> b1 = PackB1;
        Span<int> h = stackalloc int[8];

        for (int hi = 0; hi < 8; hi++)
        {
            int acc = b1[hi];
            int rowOff = hi * 6;
            for (int xi = 0; xi < 12; xi++)
            {
                int w = UnpackSignedInt4(w1[rowOff + (xi >> 1)], (xi & 1) == 0);
                acc += w * x[xi];
            }

            h[hi] = acc > 0 ? (acc >> 4) : 0;
        }

        ReadOnlySpan<byte> w2 = PackW2;
        ReadOnlySpan<int> b2 = PackB2;
        Span<int> scores = stackalloc int[4];

        for (int arm = 0; arm < 4; arm++)
        {
            int acc = b2[arm];
            int rowOff = arm * 4;
            for (int hi = 0; hi < 8; hi++)
            {
                int w = UnpackSignedInt4(w2[rowOff + (hi >> 1)], (hi & 1) == 0);
                acc += w * h[hi];
            }

            scores[arm] = acc;
        }

        // Hard safety guard: never pick GPU instancing unless explicitly enabled,
        // unnamed, and N >= 4.
        if (!f.AllowGpuInstancing || f.PreserveNodeNames || n < 4)
        {
            scores[2] = int.MinValue / 2;
            scores[3] = int.MinValue / 2;
        }

        int bestArm = 1;
        int bestScore = scores[1];
        if (scores[0] > bestScore)
        {
            bestScore = scores[0];
            bestArm = 0;
        }

        if (scores[2] > bestScore)
        {
            bestScore = scores[2];
            bestArm = 2;
        }

        if (scores[3] > bestScore)
        {
            bestArm = 3;
        }

        return (ScenePackStrategy)bestArm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int UnpackSignedInt4(byte packed, bool highNibble)
    {
        int nibble = highNibble ? ((packed >> 4) & 0x0F) : (packed & 0x0F);
        return nibble >= 8 ? nibble - 16 : nibble;
    }
}
