namespace Acurati.TracedGi {
    /// <summary>
    /// A component that names the room it stands in, so that the room finder, the built cells and the volume's Inspector
    /// call the room what the scene calls it. Rooms without one are numbered by size, largest first.
    /// </summary>
    public interface ITracedGiRoomName {
        string RoomName { get; }
    }
}
