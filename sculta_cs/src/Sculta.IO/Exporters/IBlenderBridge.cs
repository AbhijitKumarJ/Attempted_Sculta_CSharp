using System.Threading;
using System.Threading.Tasks;

namespace Sculta.IO.Exporters;

public interface IBlenderBridge
{
    void ExportBlendFromGlb(byte[] glbBytes, string outputBlendPath);

    Task ExportBlendFromGlbAsync(
        byte[] glbBytes,
        string outputBlendPath,
        CancellationToken cancellationToken = default);
}

