using System.Threading.Tasks;
using Content.Shared.Silicons.StationAi;

namespace Content.Server._Triad.Drydock;

public sealed partial class DrydockSystem
{
    private async Task PurgeStationAiEntitiesSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var toDelete = new List<EntityUid>();

        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (TryComp<StationAiCoreComponent>(uid, out var core) && core.RemoteEntity is { } eye)
            {
                toDelete.Add(eye);
                continue;
            }

            if (!HasComp<StationAiHeldComponent>(uid))
                continue;

            toDelete.Add(uid);
        }

        await StoreSweep(ctx, slice, DrydockPhase.Gate, toDelete, uid =>
        {
            if (TerminatingOrDeleted(uid))
                return;

            Del(uid);
        });
    }
}
