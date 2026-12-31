using UmbraSync.API.Dto.CharaData;
using UmbraSync.API.Dto.StageShare;

namespace MareSynchronosServer.Utils;

public readonly record struct ShareAddress(bool IsIndoor, long World, long District, int Ward, int Division, int House, int Room)
{
    private const int LastWard = 30;
    private const int LastPlot = 60;
    private const int PlotsPerDivision = 30;
    private const int ApartmentHouse = 101;
    private const int Subdivision = 2;

    public bool IsResidential => Ward > 0;

    public bool IsPlausible => World > 0 && District > 0 && Ward is >= 0 and <= LastWard && House is >= 0 and <= ApartmentHouse && Room >= 0;

    public bool IsSameAs(ShareAddress other) => this == other || (!IsIndoor && IsResidential && this with { Division = other.Division } == other);

    public ShareAddress Home => IsIndoor
        ? this with { Room = House <= LastPlot ? 0 : Room }
        : this with { House = 0, Room = 0 };

    public static ShareAddress From(StageLocationDto location)
        => FromStage(location.WorldId, location.TerritoryId, location.WardId, location.DivisionId, location.HouseId, location.RoomId);

    public static ShareAddress FromStage(long world, int territory, int ward, int division, int house, int room)
    {
        if (house < 0 || room < 0) return Outdoor(world, territory, ward, division, Math.Max(0, house), Math.Max(0, room));
        if (house == 0) return Indoor(world, territory, ward, division, ApartmentHouse, room);
        return Indoor(world, territory, ward, division, house + (division == Subdivision && house <= PlotsPerDivision ? PlotsPerDivision : 0), room);
    }

    public static ShareAddress From(LocationInfo location)
        => FromLocation(location.ServerId, location.TerritoryId, location.WardId, location.DivisionId, location.HouseId, location.RoomId);

    public static ShareAddress FromLocation(uint world, uint territory, uint ward, uint division, uint house, uint room)
        => house == 0
            ? Outdoor(world, territory, (int)ward, (int)division, 0, 0)
            : Indoor(world, territory, (int)ward, (int)division, (int)house, (int)room);

    private static ShareAddress Outdoor(long world, long territory, int ward, int division, int house, int room)
        => new(false, world, territory, Math.Max(0, ward), ward > 0 ? Math.Max(0, division) : 0, house, room);

    private static ShareAddress Indoor(long world, long territory, int ward, int division, int house, int room)
        => house <= LastPlot
            ? new(true, world, DistrictOf(territory), ward, 0, house, room)
            : new(true, world, DistrictOf(territory), ward, division, ApartmentHouse, room);

    private static long DistrictOf(long territory) => territory switch
    {
        282 or 283 or 284 or 384 or 423 or 573 or 608 => 339,
        342 or 343 or 344 or 385 or 425 or 574 or 609 => 340,
        345 or 346 or 347 or 386 or 424 or 575 or 610 => 341,
        649 or 650 or 651 or 652 or 653 or 654 or 655 => 641,
        980 or 981 or 982 or 983 or 984 or 985 or 999 => 979,
        _ => territory,
    };
}
