namespace PerfectDark;

/// <summary>Pushable and grabbable setup objects. Sweep the footprint before moving,
/// including on a turn, so a carried bed cannot pass through a wall or a closed gate.</summary>
public sealed class PdMovable : Component
{
	ModelRenderer _model;
	PdThing _item;
	PlayerController _holder;
	float _reach;
	[Property] public float HoverHeight { get; set; }
	internal float Surface => HoverHeight > 0 ? WorldPosition.z - HoverHeight : _model.IsValid() ? _model.Bounds.Mins.z : WorldPosition.z;

	protected override void OnStart()
	{
		_model = GetComponent<ModelRenderer>();
		_item = GetComponent<PdThing>();
	}

	internal void Grab( PlayerController player, bool scripted )
	{
		if ( !player.IsValid() || player.IsDucking || !_model.IsValid() ) return;
		if ( !scripted && (_item.ObjectFlags3 & 2) == 0 ) return;
		if ( _holder == player && !scripted ) { _holder = null; return; }
		if ( _holder.IsValid() && _holder != player ) return;
		foreach ( var other in Scene.GetAllComponents<PdMovable>() ) other.Release( player );
		_holder = player;
		var size = _model.Bounds.Size;
		_reach = System.Math.Clamp( 20 + System.Math.Max( size.x, size.y ) * 0.5f, 35, 80 );
	}

	internal void Release( PlayerController player )
	{
		if ( _holder == player ) _holder = null;
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || !_model.IsValid() || !_item.IsValid() || _item.Destroyed ) return;
		var box = _model.Bounds;
		if ( _holder.IsValid() )
		{
			if ( _holder.IsDucking || !_holder.GameObject.Active || _holder.WorldPosition.Distance( box.Center ) > 150 )
			{
				_holder = null;
				return;
			}
			var aim = Rotation.FromYaw( _holder.EyeAngles.yaw ).Forward;
			var goal = _holder.WorldPosition + aim * _reach;
			var delta = (goal - box.Center).WithZ( 0 );
			Move( _holder, box, delta.Normal * System.Math.Min( delta.Length, 350 * Time.Delta ) );
			return;
		}

		if ( (_item.ObjectFlags3 & 1) == 0 ) return;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			var push = player.WishVelocity.WithZ( 0 );
			var feet = player.WorldPosition;
			if ( push.Length < 1 || feet.z > box.Maxs.z - 2 || feet.z + 48 < box.Mins.z ) continue;
			var closest = box.ClosestPoint( feet.WithZ( box.Center.z ) );
			var toward = (closest - feet).WithZ( 0 );
			if ( toward.Length > 21 || Vector3.Dot( push, toward ) <= 0 ) continue;
			Move( player, box, push.Normal * System.Math.Min( push.Length, 180 ) * Time.Delta );
			return;
		}
	}

	void Move( PlayerController player, BBox box, Vector3 delta )
	{
		if ( delta.LengthSquared < 0.0001f ) return;
		var from = box.Center;
		var to = from + delta;
		var foot = to.WithZ( Surface );
		var floor = Scene.Trace.Ray( foot + Vector3.Up * 17, foot - Vector3.Up * 24 )
			.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger" ).Run();
		if ( !floor.Hit || floor.Normal.z < 0.6f ) return;
		var level = floor.EndPosition.z;
		if ( HoverHeight > 0 )
		{
			// A centre-only probe leaves the front embedded in the slope
			// before the middle has reached it. Probe both ends and sides.
			var span = box.Size * 0.5f;
			float highest = level;
			for ( int x = -1; x <= 1; x++ )
				for ( int y = -1; y <= 1; y++ )
				{
					if ( x == 0 && y == 0 ) continue;
					var edge = foot + new Vector3( x * span.x, y * span.y, 0 );
					var support = Scene.Trace.Ray( edge + Vector3.Up * 41, edge - Vector3.Up * 24 )
						.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger" ).Run();
					if ( !support.Hit || support.StartedSolid || support.Normal.z < 0.6f ) continue;
					highest = System.Math.Max( highest, Formats.PdPlacedObject.HoverFloor( level, support.EndPosition.z, box.Mins.z - foot.z ) );
				}
			level = highest;
		}
		to = to.WithZ( from.z + level - foot.z );
		var size = new Vector3( System.Math.Max( 1, box.Size.x - 1 ), System.Math.Max( 1, box.Size.y - 1 ), System.Math.Max( 1, box.Size.z - 4 ) );
		// Keep the top and the sides of a block solid, but let its base
		// span the lip of a recessed floor switch. When the centre is over
		// the recess, the box still overlaps the higher surrounding floor.
		float lip = HoverHeight == 0 ? System.Math.Min( 4, size.z * 0.25f ) : 0;
		var raise = Vector3.Up * (lip * 0.5f);
		var tr = Scene.Trace.Box( size.WithZ( size.z - lip ), from + raise, to + raise ).IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger" ).Run();
		if ( tr.StartedSolid ) return;
		var moved = (to - from) * tr.Fraction;
		if ( tr.Hit && tr.Fraction < 1 && System.Math.Abs( tr.Normal.z ) < 0.6f )
		{
			// A corner often reaches the column beside a switch before
			// the rest of the block. Sweep again along the contact plane.
			var rest = to - from - moved;
			var (x, y) = Formats.PdPlacedObject.Slide( rest.x, rest.y, tr.Normal.x, tr.Normal.y );
			var slide = new Vector3( x, y, rest.z );
			if ( slide.LengthSquared > 0.0001f )
			{
				var at = from + moved + raise;
				var along = Scene.Trace.Box( size.WithZ( size.z - lip ), at, at + slide )
					.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger" ).Run();
				if ( !along.StartedSolid ) moved += slide * along.Fraction;
			}
		}
		WorldPosition += moved;
	}
}
