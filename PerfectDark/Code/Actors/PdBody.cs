namespace PerfectDark;

/// <summary>
/// Plays one of a character model's animations by name and keeps its head on its neck. A body and
/// its head are separate models on the cartridge, so the head is a second model that follows a bone.
/// </summary>
public sealed class PdBody : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public ModelRenderer Head { get; set; }
	[Property] public string HeadBone { get; set; }

	/// <summary>
	/// A gun in its right hand: a model placed on the hand joint exactly as that joint lies, which
	/// is how the game holds it. The models characters carry are made to sit that way.
	/// </summary>
	[Property] public ModelRenderer Gun { get; set; }
	[Property] public string HandBone { get; set; }
	[Property] public bool SkedarGrip { get; set; }

	[Property, Sync( SyncFlags.FromHost )] public string Clip { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public bool Loop { get; set; } = true;
	[Property, Sync( SyncFlags.FromHost )] public float Rate { get; set; } = 1;

	/// <summary>Sounds to make this many seconds in, by the game's names for them: a falling body's thuds.</summary>
	[Property] public List<float> ThudTimes { get; set; } = new();
	[Property] public List<int> ThudSounds { get; set; } = new();
	int _nextThud;

	/// <summary>Remove the whole object this long after it appears. Zero keeps it.</summary>
	[Property] public float Lifetime { get; set; }

	TimeSince _alive;

	protected override void OnStart() => _alive = 0;

	protected override void OnUpdate()
	{
		if ( Renderer.IsValid() && !string.IsNullOrEmpty( Clip ) )
		{
			Renderer.UseAnimGraph = false;
			if ( Renderer.Sequence.Name != Clip ) Renderer.Sequence.Name = Clip;
			Renderer.Sequence.Looping = Loop;
			Renderer.Sequence.PlaybackRate = Rate;
		}

		while ( _nextThud < ThudTimes.Count && _nextThud < ThudSounds.Count && _alive >= ThudTimes[_nextThud] )
			PdSfx.Play( ThudSounds[_nextThud++], WorldPosition );

		if ( Lifetime > 0 && _alive > Lifetime && !IsProxy ) GameObject.Destroy();
	}

	// Scripted camera tracks supply absolute, frame-by-frame transforms.
	internal bool Directed { get; set; }

	protected override void OnPreRender()
	{
		if ( Directed ) return;
		HoldGun();
		if ( !Head.IsValid() || !Renderer.IsValid() || string.IsNullOrEmpty( HeadBone ) ) return;
		if ( Renderer.TryGetBoneTransform( HeadBone, out var neck ) ) Head.WorldTransform = neck;
	}

	internal static Rotation SkedarHand => Rotation.FromAxis( Vector3.Forward, 90 ) * Rotation.FromAxis( Vector3.Up, 75.6f );

	void HoldGun()
	{
		if ( !Gun.IsValid() || !Renderer.IsValid() || string.IsNullOrEmpty( HandBone ) ) return;
		if ( !Renderer.TryGetBoneTransform( HandBone, out var hand ) ) return;
		// The Skedar hand joint has a different basis. The two local
		// rotations in chr_tick_child use the game's Z and Y
		// axes, corresponding to forward and up here.
		if ( SkedarGrip ) hand.Rotation *= SkedarHand;
		Gun.WorldTransform = hand.WithScale( Gun.WorldScale );
	}
}
