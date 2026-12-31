using Modules.Wms.Domain.Control;

namespace Modules.Wms.Application;

public interface IRfidCountRepository
{
    void Add(RfidCount count);
}
