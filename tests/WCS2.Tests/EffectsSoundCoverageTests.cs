using System.Drawing;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

// EffectsService player-facing routing (fade/shake payloads, sound gain and
// attenuation, chat/center, prop spawn requests, SkillFx cue throttling and
// echoes) through the World seam and the fade/shake/sound/prop test sinks.
// Native user messages/entities cannot exist outside the game server; the
// sinks receive exactly the validated payload production would send.
public sealed class EffectsSoundCoverageTests
{
    private sealed class Fx
    {
        public readonly FakeSkillWorld World = new();
        public readonly EffectsService Service;
        public readonly WcsConfig Config;
        public readonly List<(CCSPlayerController Player, string Sound, float Volume)> Sounds = [];
        public readonly List<(int Clr, int Duration, int Hold, int Flags)> Fades = [];
        public readonly List<(float Amp, float Freq, float Dur)> Shakes = [];
        public readonly List<(float Delay, Action Cb)> Timers = [];
        public bool ShakeOk = true;
        public float Now = 100f;

        public Fx(WcsConfig? config = null)
        {
            Config = config ?? new WcsConfig();
            Service = new EffectsService(Config,
                (delay, cb, _) => { Timers.Add((delay, cb)); return null; })
            {
                World = World,
                Clock = () => Now,
                SoundSink = (p, s, v) => Sounds.Add((p, s, v)),
                FadeSink = (_, clr, dur, hold, flags) => Fades.Add((clr, dur, hold, flags)),
                ShakeSink = (_, amp, freq, dur) => { Shakes.Add((amp, freq, dur)); return ShakeOk; }
            };
        }

        public List<float> VolumesFor(CCSPlayerController player)
            => Sounds.Where(s => ReferenceEquals(s.Player, player)).Select(s => s.Volume).ToList();
    }

    [Fact]
    public void Fade_PacksColorClampsTimesAndSkipsBotsAndInvalid()
    {
        var fx = new Fx();
        fx.World.Bot[2] = true;
        fx.Service.SendFade(fx.World.Victim, Color.Red, 100, 100);
        fx.Service.SendFade(fx.World.Stranger, Color.Red, 100, 100);
        Assert.Empty(fx.Fades);

        fx.Service.SendFade(fx.World.Owner, Color.FromArgb(128, 10, 20, 30), -5, 200, flags: 3);
        var fade = Assert.Single(fx.Fades);
        Assert.Equal(10 | (20 << 8) | (30 << 16) | (128 << 24), fade.Clr);
        Assert.Equal((0, 200, 3), (fade.Duration, fade.Hold, fade.Flags));
    }

    [Fact]
    public void Shake_ClampsPayloadAndPropagatesFailure()
    {
        var fx = new Fx();
        Assert.True(fx.Service.TrySendShake(fx.World.Owner, 100f, 0f, 99f));
        Assert.Equal((30f, 1f, 5f), Assert.Single(fx.Shakes));

        fx.ShakeOk = false;
        Assert.False(fx.Service.TrySendShake(fx.World.Owner, 5f, 10f, 1f));
        fx.Service.SendShake(fx.World.Owner, 0f, 999f, 0f);
        Assert.Equal((1f, 250f, 0.1f), fx.Shakes[^1]);

        fx.World.Bot[1] = true;
        Assert.False(fx.Service.TrySendShake(fx.World.Owner, 5f, 10f, 1f));
        Assert.Equal(3, fx.Shakes.Count);
    }

    [Fact]
    public void PlaySound_AppliesListenerGainAndMuteButNotificationBypasses()
    {
        var fx = new Fx();
        fx.Service.ResolveSession = _ => new PlayerSession { SkillSoundVolume = 25 };
        fx.Service.PlaySound(fx.World.Owner, "Weapon_Taser.Hit");
        Assert.Equal(0.25f, Assert.Single(fx.Sounds).Volume);

        fx.Service.UpdateConfig(new WcsConfig { SkillSounds = false });
        fx.Service.PlaySound(fx.World.Owner, "Weapon_Taser.Hit");
        Assert.Single(fx.Sounds); // muted: gain 0 never reaches the sink
        fx.Service.PlayNotificationSound(fx.World.Owner, "UI.XP.LevelUp");
        Assert.Equal(1f, fx.Sounds[^1].Volume);

        fx.World.Bot[1] = true;
        fx.Service.PlaySound(fx.World.Owner, "Weapon_Taser.Hit");
        fx.Service.PlayNotificationSound(fx.World.Owner, "UI.XP.LevelUp");
        fx.Service.PlaySound(fx.World.Victim, "bad;sound");
        Assert.Equal(2, fx.Sounds.Count);
    }

    [Fact]
    public void EmitSound_FileAndUiRoutesClampVolumeAndSkipBots()
    {
        var fx = new Fx();
        fx.Service.EmitSound(fx.World.Owner, "sounds/wcs/hit.vsnd", 0.5f);
        Assert.Equal("sounds/wcs/hit.vsnd", Assert.Single(fx.Sounds).Sound);

        fx.Service.EmitSound(fx.World.Owner, "UIPanorama.equip_musicKit", 5f);
        Assert.Equal(1f, fx.Sounds[^1].Volume);

        fx.World.Bot[1] = true;
        fx.Service.EmitSound(fx.World.Owner, "UI.XP.LevelUp");
        fx.Service.EmitSound(fx.World.Owner, "sounds/wcs/hit.vsnd");
        Assert.Equal(2, fx.Sounds.Count);
    }

    [Fact]
    public void EmitSound_WorldSoundAttenuatesByListenerDistance()
    {
        var fx = new Fx();
        // Emitter at OriginValue (10,20,30); victim 400u away -> half volume.
        fx.World.Origins[2] = new Vector(410, 20, 30);
        fx.Service.EmitSound(fx.World.Owner, "Weapon_Taser.Hit", 2f);
        Assert.Equal([1f], fx.VolumesFor(fx.World.Owner));
        Assert.Equal([0.5f], fx.VolumesFor(fx.World.Victim));

        // Beyond hearing range the victim hears nothing; the actor still does.
        fx.World.Origins[2] = new Vector(2000, 20, 30);
        fx.Service.EmitSound(fx.World.Owner, "Weapon_Taser.Hit");
        Assert.Equal(2, fx.VolumesFor(fx.World.Owner).Count);
        Assert.Single(fx.VolumesFor(fx.World.Victim));
    }

    [Fact]
    public void EmitSound_ConcealedActorAndMutedConfigStayLocalOrSilent()
    {
        var fx = new Fx();
        fx.World.HiddenSlots.Add(1);
        fx.Service.EmitSound(fx.World.Owner, "Weapon_Taser.Hit");
        Assert.Single(fx.Sounds);
        Assert.Same(fx.World.Owner, fx.Sounds[0].Player);

        var muted = new Fx(new WcsConfig { SkillSounds = false });
        muted.Service.EmitSound(muted.World.Owner, "Weapon_Taser.Hit");
        Assert.Empty(muted.Sounds);

        var noOrigin = new Fx();
        noOrigin.World.OriginMissing = true;
        noOrigin.Service.EmitSound(noOrigin.World.Owner, "Weapon_Taser.Hit");
        Assert.Empty(noOrigin.Sounds);
    }

    [Fact]
    public void PlaySoundAll_OnlyConnectedHumansHearIt()
    {
        var fx = new Fx();
        fx.World.PlayerList.Add(fx.World.Stranger);
        fx.World.Valid.Add(fx.World.Stranger);
        fx.World.ConnectedSet.Add(fx.World.Stranger);
        fx.World.Bot[3] = true;
        fx.World.ConnectedSet.Remove(fx.World.Victim);

        fx.Service.PlaySoundAll("Weapon_Taser.Hit");
        Assert.Single(fx.Sounds);
        Assert.Same(fx.World.Owner, fx.Sounds[0].Player);

        fx.World.ConnectedSet.Add(fx.World.Victim);
        fx.Service.PlaySoundAll("Weapon_Taser.Hit");
        Assert.Equal(3, fx.Sounds.Count);
        fx.Service.PlaySoundAll("bad;sound");
        Assert.Equal(3, fx.Sounds.Count);
    }

    [Fact]
    public void PrintChatAndCenter_PrefixNoticeAndFallback()
    {
        var fx = new Fx();
        fx.Service.PrintChat(fx.World.Owner, "hello");
        Assert.Contains("[WCS2]", Assert.Single(fx.World.ChatMessages));
        Assert.Contains("hello", fx.World.ChatMessages[0]);

        fx.World.Bot[2] = true;
        fx.Service.PrintChat(fx.World.Victim, "bot");
        fx.Service.PrintCenter(fx.World.Victim, "bot");
        Assert.Single(fx.World.ChatMessages);
        Assert.Empty(fx.World.CenterMessages);

        fx.Service.PrintCenter(fx.World.Owner, "plain");
        Assert.Equal(["plain"], fx.World.CenterMessages);

        fx.Service.ShowNotice = (_, _) => true;
        fx.Service.PrintCenter(fx.World.Owner, "panel");
        Assert.Single(fx.World.CenterMessages);

        fx.Service.ShowNotice = (_, _) => false;
        fx.Service.PrintCenter(fx.World.Owner, "fallback");
        Assert.Equal(["plain", "fallback"], fx.World.CenterMessages);
    }

    [Fact]
    public void MarkCritical_ReportsAttackerAndVictimSlots()
    {
        var fx = new Fx();
        (int, int)? seen = null;
        fx.Service.OnCritical = (a, v) => seen = (a, v);
        fx.Service.MarkCritical(fx.World.Owner, fx.World.Victim);
        Assert.Equal((1, 2), seen);
    }

    [Fact]
    public void SpawnPhysicsProp_BlankModelUsesDefaultAndPassesPayload()
    {
        var fx = new Fx();
        var token = (CBreakableProp)RuntimeHelpers.GetUninitializedObject(typeof(CBreakableProp));
        var requests = new List<(string Model, bool Explosive, float Dmg, float Radius, float Lifetime)>();
        fx.Service.PropSink = (_, _, model, explosive, dmg, radius, _, lifetime) =>
        {
            requests.Add((model, explosive, dmg, radius, lifetime));
            return token;
        };

        var prop = fx.Service.SpawnPhysicsProp(new Vector(0, 0, 0), new QAngle(0, 0, 0), "  ",
            explosive: true, explosionDamage: 50f, explosionRadius: 100f,
            owner: fx.World.Owner, lifetime: 12f);
        Assert.Same(token, prop);
        Assert.Equal((fx.Config.DefaultBarrelModel, true, 50f, 100f, 12f), Assert.Single(requests));

        fx.Service.SpawnPhysicsProp(new Vector(0, 0, 0), new QAngle(0, 0, 0), "models/custom.vmdl");
        Assert.Equal("models/custom.vmdl", requests[^1].Model);
        Assert.False(requests[^1].Explosive);
    }

    [Fact]
    public void SkillFxCue_ThrottlesRepeatsWithHealWindow()
    {
        var fx = new Fx(); // not precached: cue-only path
        fx.Service.PlaySkillFx(SkillFx.Strike, new Vector(10, 20, 30), fx.World.Owner);
        int first = fx.Sounds.Count;
        Assert.True(first >= 2); // actor + nearby victim
        Assert.All(fx.Sounds, s => Assert.Equal("Weapon_Taser.Hit", s.Sound));

        fx.Service.PlaySkillFx(SkillFx.Strike, new Vector(10, 20, 30), fx.World.Owner);
        Assert.Equal(first, fx.Sounds.Count);

        fx.Now += 0.61f;
        fx.Service.PlaySkillFx(SkillFx.Strike, new Vector(10, 20, 30), fx.World.Owner);
        Assert.True(fx.Sounds.Count > first);

        fx.Service.PlaySkillFx(SkillFx.Heal, new Vector(10, 20, 30), fx.World.Owner);
        int healed = fx.Sounds.Count;
        fx.Now += 1f; // heal cues throttle for 6s, not 0.6s
        fx.Service.PlaySkillFx(SkillFx.Heal, new Vector(10, 20, 30), fx.World.Owner);
        Assert.Equal(healed, fx.Sounds.Count);
        fx.Now += 6f;
        fx.Service.PlaySkillFx(SkillFx.Heal, new Vector(10, 20, 30), fx.World.Owner);
        Assert.True(fx.Sounds.Count > healed);
    }

    [Fact]
    public void SkillFxCue_SlamAndRewindEchoLayersFireFromTimers()
    {
        var slam = new Fx();
        slam.Service.PlaySkillFx(SkillFx.Slam, new Vector(10, 20, 30), slam.World.Owner);
        Assert.Equal(3, slam.Timers.Count);
        foreach (var (_, cb) in slam.Timers.ToList()) cb();
        Assert.Contains(slam.Sounds, s => s.Sound == "Breakable.Concrete");
        Assert.Contains(slam.Sounds, s => s.Sound == "weapon.bass.impact");

        var rewind = new Fx();
        rewind.Service.PlaySkillFx(SkillFx.Rewind, new Vector(10, 20, 30), rewind.World.Owner);
        Assert.Contains(rewind.Sounds, s => s.Sound == "Gloves.Swish");
        Assert.Equal(2, rewind.Timers.Count);
        foreach (var (_, cb) in rewind.Timers.ToList()) cb();
        Assert.Contains(rewind.Sounds, s => s.Sound == "Player.GhostKnifeSwish");
        Assert.Contains(rewind.Sounds, s => s.Sound == "Weapon_Taser.ChargeReady_Zap");

        // Echoes re-validate identity: a disconnected owner hears nothing more.
        var gone = new Fx();
        gone.Service.PlaySkillFx(SkillFx.Rewind, new Vector(10, 20, 30), gone.World.Owner);
        int before = gone.Sounds.Count;
        gone.World.Valid.Remove(gone.World.Owner);
        foreach (var (_, cb) in gone.Timers.ToList()) cb();
        Assert.Equal(before, gone.Sounds.Count);
    }

    [Fact]
    public void SkillFx_ConcealedListenerHearsOnlyOwnCueExceptSpirit()
    {
        var fx = new Fx();
        fx.World.HiddenSlots.Add(1);
        fx.Service.PlaySkillFx(SkillFx.Strike, new Vector(10, 20, 30), fx.World.Owner);
        Assert.Single(fx.Sounds);
        Assert.Same(fx.World.Owner, fx.Sounds[0].Player);

        // Spirit is the concealed effect itself: cue runs, but PlayWorld keeps
        // a hidden actor inaudible to everyone else.
        fx.Service.PlaySkillFx(SkillFx.Spirit, new Vector(10, 20, 30), fx.World.Owner);
        Assert.Equal(2, fx.Sounds.Count);
        Assert.All(fx.Sounds, s => Assert.Same(fx.World.Owner, s.Player));

        fx.Service.PlaySkillFx(SkillFx.Strike, new Vector(10, 20, 30), fx.World.Stranger);
        Assert.Equal(2, fx.Sounds.Count);
    }

    [Fact]
    public void SkillFx_ImpactEffectsDoNotDoubleCue()
    {
        var fx = new Fx();
        fx.Service.PlaySkillFx(SkillFx.IceArmor, new Vector(10, 20, 30), fx.World.Owner);
        int first = fx.Sounds.Count;
        Assert.True(first > 0);
        fx.Now += 0.1f;
        fx.Service.PlaySkillFx(SkillFx.IceArmor, new Vector(10, 20, 30), fx.World.Owner);
        Assert.Equal(first, fx.Sounds.Count);
    }
}
