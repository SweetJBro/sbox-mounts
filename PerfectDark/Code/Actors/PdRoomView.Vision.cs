using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

public sealed partial class PdRoomView
{
	internal PdScanner Scanner = PdScanner.Default;
	internal Material ScanMaterial;
	int _vision;
	readonly Dictionary<ModelRenderer, Material> _overrides = new();
	readonly HashSet<ModelRenderer> _tinted = new();
	readonly HashSet<ModelRenderer> _hands = new();

	// Apply per-renderer attributes after room selection. A newly opened room,
	// a weapon pickup and a spawned guard can all enter an already active view.
	void ApplyVision( int mode, Vector3 focus )
	{
		_vision = mode;
		bool scan = mode is PdScanner.FarSight or PdScanner.XRay;
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			if ( !renderer.IsValid() || !renderer.GameObject.Active ) continue;
			// X-ray vision omits the first-person layer. Keep animation and
			// weapon logic running while both the gun and any fitted arms are hidden.
			if ( scan && renderer.RenderOptions.Overlay && renderer.Components.GetInAncestorsOrSelf<PdGunModel>() is not null )
			{
				_hands.Add( renderer );
				renderer.RenderOptions.Overlay = false;
			}
			if ( _tinted.Add( renderer ) )
			{
				bool room = renderer == Skyline || renderer.GetComponent<PdRoom>() is not null;
				int kind = room ? 0 : renderer.Components.GetInAncestorsOrSelf<PdGuard>() is not null ? 2 : 1;
				if ( scan && room && ScanMaterial is not null )
				{
					_overrides[renderer] = renderer.MaterialOverride;
					renderer.MaterialOverride = ScanMaterial;
				}
				renderer.Attributes.Set( "PdVision", new Vector4( mode, kind, Scanner.Objects * ModelBuilding.Inches, Scanner.Rooms * ModelBuilding.Inches ) );
			}
			if ( scan ) renderer.Attributes.Set( "PdFocus", focus );
		}
	}

	void ClearVision()
	{
		foreach ( var renderer in _hands )
			if ( renderer.IsValid() ) renderer.RenderOptions.Overlay = true;
		_hands.Clear();
		foreach ( var (renderer, material) in _overrides )
			if ( renderer.IsValid() && renderer.MaterialOverride == ScanMaterial ) renderer.MaterialOverride = material;
		_overrides.Clear();
		foreach ( var renderer in _tinted )
		{
			if ( !renderer.IsValid() ) continue;
			renderer.Attributes.Set( "PdVision", Vector4.Zero );
			renderer.Attributes.Set( "PdFocus", Vector3.Zero );
		}
		_tinted.Clear();
		_vision = 0;
	}
}
