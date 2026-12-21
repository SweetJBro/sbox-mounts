namespace PerfectDark.Formats;

/// <summary>Stage scanner distances, in the ROM's coordinate system.</summary>
public readonly record struct PdScanner( int Objects, int Rooms )
{
	public static PdScanner Default => new( 400, 400 );
	public const int FarSight = 22, Night = 45, XRay = 47, Infrared = 48;
	public static int Mode( int device, bool rifle, bool locked ) =>
		locked ? 0 : device is Night or Infrared or XRay ? device : rifle ? FarSight : 0;

	public bool InView( float[] box, (float X, float Y, float Z) focus )
		=> box[0] <= focus.X + Rooms && box[1] >= focus.X - Rooms
			&& box[2] <= focus.Y + Rooms && box[3] >= focus.Y - Rooms
			&& box[4] <= focus.Z + Rooms && box[5] >= focus.Z - Rooms;

	// X-ray visibility follows the focus volume, independently of opaque walls.
	public PdPortalView.Sight Visible( PdLevel level, (float X, float Y, float Z) focus )
	{
		var sight = new PdPortalView.Sight();
		foreach ( var (room, box) in level.RoomBoxes )
			if ( InView( box, focus ) )
			{
				sight.Rooms.Add( room );
				sight.Boxes[room] = (-1, -1, 1, 1);
			}
		return sight;
	}
}
