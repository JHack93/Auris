using Auris.Contracts.Pipe;
using Auris.Service.Audio;

namespace Auris.Service.Tests.Audio;

/// <summary>
/// docs/service/17-audio-endpoint-identity.md §17.2–§17.3: tier keys, heuristics and the match cascade. Instance IDs, container IDs,
/// slots and names are real values read from a development machine: Realtek USB onboard audio (analog and digital
/// outputs on one interface), Logitech G635 headset (render and capture on one interface), Logitech StreamCam, NVIDIA
/// HDMI audio.
/// </summary>
public class AudioIdentityTests
{
    private const string StreamCam = @"USB\VID_046D&PID_0893\F2A37825";
    private const string Headset = @"USB\VID_046D&PID_0A89\00000000";
    private const string Realtek = @"USB\VID_0B05&PID_1B7C\A&2648020B&0&16";
    private const string NvidiaHdmi = @"HDAUDIO\FUNC_01&VEN_10DE&DEV_00A4&SUBSYS_104388BF&REV_1001\5&2BA37E63&0&0001";

    private static readonly Guid HeadsetContainer = new("287f733c-1a27-5a09-974f-24e144b330de");
    private static readonly Guid System = AudioIdentityKeys.SystemContainerId;

    private static readonly AudioEndpointSlot RealtekAnalog = new(@"\waveout2", 65536);
    private static readonly AudioEndpointSlot RealtekDigital = new(@"\waveout5", 65536);
    private static readonly AudioEndpointSlot HeadsetOut = new(@"\global", 65539);
    private static readonly AudioEndpointSlot HeadsetIn = new(@"\global", 65538);

    private static AudioIdentitySnapshot Id(
        string name,
        AudioFlow flow = AudioFlow.Render,
        string? hardware = null,
        Guid? container = null,
        AudioEndpointSlot? slot = null,
        uint? formFactor = null,
        string? adapter = null) =>
        new(name, flow, hardware, container, name, adapter, slot, formFactor);

    private static AudioIdentitySnapshot RealtekSpeakers(string name = "Altoparlanti") => Id(name, hardware: Realtek, container: System, slot: RealtekAnalog, formFactor: 1);

    private static AudioIdentitySnapshot RealtekSpdif(string name = "Realtek Digital Output") => Id(name, hardware: Realtek, container: System, slot: RealtekDigital, formFactor: 8);

    private static IReadOnlyList<AudioMatch<string, string>> Resolve(
        (string Item, AudioIdentitySnapshot Identity)[] endpoints,
        (string Item, AudioIdentitySnapshot Identity)[] candidates) =>
        AudioIdentityMatcher.Resolve(endpoints, candidates);

    private static Dictionary<string, (string Candidate, AudioMatchTier Tier)> Map(IReadOnlyList<AudioMatch<string, string>> matches) =>
        matches.ToDictionary(m => m.Endpoint, m => (m.Candidate, m.Tier));

    // ------------------------------------------------------------------ keys

    [Theory]
    [InlineData(StreamCam, true)]
    [InlineData(Headset, true)] // a placeholder-looking serial is still a device-reported one
    [InlineData(Realtek, false)]
    [InlineData(NvidiaHdmi, false)]
    [InlineData(@"USB\VID_046D&PID_0A89&MI_00\9&4087404&0&0000", false)]
    [InlineData(@"USB\VID_046D&PID_0893", false)]
    [InlineData(@"USB\\F2A37825", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void HardwareSerial_IsUsableOnlyWhenTheInstanceSegmentIsGenuine(string? instanceId, bool usable) =>
        Assert.Equal(usable, AudioIdentityKeys.HardwareSerial(instanceId) is not null);

    [Fact]
    public void LocationAndModel_ComeFromTheWholeInstanceId_CaseInsensitively()
    {
        Assert.Equal(AudioIdentityKeys.Location(Realtek), AudioIdentityKeys.Location(Realtek.ToLowerInvariant()));
        Assert.Equal(@"USB\VID_0B05&PID_1B7C", AudioIdentityKeys.Model(Realtek));
        Assert.Equal(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_00A4&SUBSYS_104388BF&REV_1001", AudioIdentityKeys.Model(NvidiaHdmi));
        Assert.Null(AudioIdentityKeys.Model(@"USB\VID_046D&PID_0893"));
        Assert.NotEqual(AudioIdentityKeys.HardwareSerial(@"USB\VID_1111&PID_2222\00000000"), AudioIdentityKeys.HardwareSerial(Headset));
    }

    [Fact]
    public void Container_SystemAndEmptyIds_AreUnusable()
    {
        Assert.Null(AudioIdentityKeys.Container(System));
        Assert.Null(AudioIdentityKeys.Container(Guid.Empty));
        Assert.Null(AudioIdentityKeys.Container(null));
        Assert.Equal(HeadsetContainer, AudioIdentityKeys.Container(HeadsetContainer));
    }

    [Fact]
    public void NoTierKey_EverUsesAUserEditableName()
    {
        var original = RealtekSpeakers("Altoparlanti") with { FriendlyName = "Altoparlanti (Realtek USB Audio)" };
        var renamed = RealtekSpeakers("Desk speakers") with { FriendlyName = "Desk speakers (Realtek USB Audio)" };

        Assert.All(AudioIdentityKeys.Tiers, tier => Assert.Equal(AudioIdentityKeys.For(tier, original), AudioIdentityKeys.For(tier, renamed)));
    }

    [Fact]
    public void Slot_IsParsedFromTheFilterInterfaceReferenceString_AndRoundTrips()
    {
        var slot = AudioEndpointSlot.FromFilterInterface(
            @"\\?\usb#vid_0b05&pid_1b7c&mi_00#b&29fdb60&0&0000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\WaveOut2", 65536);

        Assert.Equal(RealtekAnalog, slot);
        Assert.True(AudioEndpointSlot.TryParse(slot.ToString(), out var parsed));
        Assert.Equal(slot, parsed);
        Assert.False(AudioEndpointSlot.TryParse("no-pin", out _));
    }

    [Theory]
    [InlineData(new[] { @"USB\VID_046D&PID_0A89&MI_00\9&4087404&0&0000", Headset, @"USB\ROOT_HUB30\4&1" }, Headset)] // composite
    [InlineData(new[] { StreamCam, @"USB\ROOT_HUB30\4&1" }, StreamCam)] // non-composite
    [InlineData(new[] { NvidiaHdmi, @"PCI\VEN_10DE&DEV_22BB\4&1babdf5b&0&0109" }, NvidiaHdmi)]
    [InlineData(new[] { @"USB\VID_0B05&PID_1B7C&MI_00\b&29fdb60&0&0000" }, null)] // only an interface: nothing to pick
    [InlineData(new string[0], null)]
    public void HardwareLineage_SkipsUsbInterfaceFunctions(string[] ancestors, string? expected) =>
        Assert.Equal(expected, AudioHardwareLineage.SelectHardwareInstance(ancestors));

    // ------------------------------------------------------------------ siblings

    [Fact]
    public void SiblingOutputsOfOneCard_AreEachRecognized_EvenRenamedToTheSameName()
    {
        var matches = Map(Resolve(
            [("digital-now", RealtekSpdif("Same name")), ("analog-now", RealtekSpeakers("Same name"))],
            [("analog", RealtekSpeakers()), ("digital", RealtekSpdif())]));

        Assert.Equal(("analog", AudioMatchTier.Location), matches["analog-now"]);
        Assert.Equal(("digital", AudioMatchTier.Location), matches["digital-now"]);
    }

    [Fact]
    public void OnlyOneSiblingPersisted_TheOtherIsNeverMistakenForIt()
    {
        // The analog output is saved; the digital one is not. Whichever is looked at first, only the analog one matches.
        var matches = Resolve([("digital-now", RealtekSpdif()), ("analog-now", RealtekSpeakers())], [("analog", RealtekSpeakers())]);
        Assert.Equal(("analog-now", "analog"), (Assert.Single(matches).Endpoint, matches[0].Candidate));

        Assert.Empty(Resolve([("digital-now", RealtekSpdif())], [("analog", RealtekSpeakers())]));
    }

    [Fact]
    public void HeadsetInputAndOutput_AreTwoEntities_BySerialSlotAndFlow()
    {
        var matches = Map(Resolve(
            [("mic-now", Id("Headset G635", AudioFlow.Capture, Headset, HeadsetContainer, HeadsetIn)),
             ("spk-now", Id("Headset G635", AudioFlow.Render, Headset, HeadsetContainer, HeadsetOut))],
            [("spk", Id("Altoparlanti", AudioFlow.Render, Headset, HeadsetContainer, HeadsetOut)),
             ("mic", Id("Microfono", AudioFlow.Capture, Headset, HeadsetContainer, HeadsetIn))]));

        Assert.Equal(("mic", AudioMatchTier.HardwareSerial), matches["mic-now"]);
        Assert.Equal(("spk", AudioMatchTier.HardwareSerial), matches["spk-now"]);
    }

    // ------------------------------------------------------------------ same unit, another place

    [Fact]
    public void SerialBearingDevice_MovedToAnotherPort_IsTheSameUnit()
    {
        var persisted = ("cam", Id("Microfono", AudioFlow.Capture, StreamCam, Guid.NewGuid(), new(@"\global", 65537)));
        var moved = ("cam-now", Id("StreamCam", AudioFlow.Capture, StreamCam, Guid.NewGuid(), new(@"\global", 65537)));

        Assert.Equal(AudioMatchTier.HardwareSerial, Assert.Single(Resolve([moved], [persisted])).Tier);
    }

    [Fact]
    public void DeviceWithoutSerial_IsRecognizedByContainer_ThenByLocation()
    {
        var container = Guid.NewGuid();
        var slot = new AudioEndpointSlot(@"\global", 65536);
        var byContainer = Resolve(
            [("now", Id("Mic", AudioFlow.Capture, @"USB\VID_1&PID_2\7&def&0&4", container, slot))],
            [("mic", Id("Mic", AudioFlow.Capture, @"USB\VID_1&PID_2\7&abc&0&1", container, slot))]);
        Assert.Equal(AudioMatchTier.ContainerId, Assert.Single(byContainer).Tier);

        var byLocation = Resolve([("now", RealtekSpeakers("Renamed"))], [("analog", RealtekSpeakers())]);
        Assert.Equal(AudioMatchTier.Location, Assert.Single(byLocation).Tier);
    }

    [Fact]
    public void TwoIdenticalDevicesWithoutSerial_BothPresent_EachKeepsItsOwnEntityByPort()
    {
        var slot = new AudioEndpointSlot(@"\global", 65536);
        AudioIdentitySnapshot Unit(string port) => Id("USB Mic", AudioFlow.Capture, $@"USB\VID_1&PID_2\7&{port}&0&1", System, slot);

        var matches = Map(Resolve([("b-now", Unit("bbb")), ("a-now", Unit("aaa"))], [("a", Unit("aaa")), ("b", Unit("bbb"))]));

        Assert.Equal(("a", AudioMatchTier.Location), matches["a-now"]);
        Assert.Equal(("b", AudioMatchTier.Location), matches["b-now"]);
    }

    // ------------------------------------------------------------------ replacement

    [Fact]
    public void AnotherUnitOfTheSameModel_ReplacesAnAbsentOne()
    {
        var old = ("mic", Id("Microfono", AudioFlow.Capture, @"USB\VID_046D&PID_0893\OLDUNIT", Guid.NewGuid(), new(@"\global", 65537)));
        var replacement = ("new", Id("Microfono", AudioFlow.Capture, StreamCam, Guid.NewGuid(), new(@"\global", 65537)));

        Assert.Equal(AudioMatchTier.Model, Assert.Single(Resolve([replacement], [old])).Tier);
    }

    [Fact]
    public void Replacement_IsNotGuessed_WhenTwoUnitsCouldBeIt_OrItCouldBeTwoUnits()
    {
        var slot = new AudioEndpointSlot(@"\global", 65537);
        AudioIdentitySnapshot Unit(string serial) => Id("Microfono", AudioFlow.Capture, $@"USB\VID_046D&PID_0893\{serial}", null, slot);

        Assert.Empty(Resolve([("x", Unit("NEW1")), ("y", Unit("NEW2"))], [("old", Unit("OLD"))]));
        Assert.Empty(Resolve([("x", Unit("NEW1"))], [("old1", Unit("OLD1")), ("old2", Unit("OLD2"))]));
    }

    [Fact]
    public void AStrongMatch_LeavesThePool_AndResolvesWhatWasAmbiguousBelow()
    {
        var slot = new AudioEndpointSlot(@"\global", 65537);
        AudioIdentitySnapshot Unit(string serial) => Id("Microfono", AudioFlow.Capture, $@"USB\VID_046D&PID_0893\{serial}", null, slot);

        // KEEP is the same unit as before; NEW replaces the absent GONE. By model alone both newcomers would be ambiguous.
        var matches = Map(Resolve([("new", Unit("NEW")), ("keep", Unit("KEEP"))], [("gone", Unit("GONE")), ("kept", Unit("KEEP"))]));

        Assert.Equal(("kept", AudioMatchTier.HardwareSerial), matches["keep"]);
        Assert.Equal(("gone", AudioMatchTier.Model), matches["new"]);
    }

    [Fact]
    public void AdapterName_StandsInForTheModel_OnlyWhenTheHardwareNodeIsUnknown()
    {
        var slot = new AudioEndpointSlot(@"\wave", 1);
        var persisted = ("virtual", Id("Line 1", adapter: "Virtual Audio Cable", slot: slot));

        Assert.Equal(AudioMatchTier.AdapterName, Assert.Single(Resolve([("now", Id("Renamed", adapter: "Virtual Audio Cable", slot: slot))], [persisted])).Tier);
        Assert.Empty(Resolve([("now", Id("Line 1", adapter: "Other Cable", slot: slot))], [persisted]));
    }

    // ------------------------------------------------------------------ driver changes

    [Fact]
    public void DriverChangeRenumberingSlots_FallsBackToFormFactor_ForTheSameUnit()
    {
        // The inbox Microsoft driver put every jack on \msft_wave; the Realtek driver uses one filter per jack.
        var candidates = new[]
        {
            ("analog", Id("Altoparlanti", hardware: Realtek, container: System, slot: new(@"\msft_wave", 65543), formFactor: 1)),
            ("digital", Id("Uscita digitale", hardware: Realtek, container: System, slot: new(@"\msft_wave", 65547), formFactor: 8)),
        };

        var matches = Map(Resolve([("analog-now", RealtekSpeakers()), ("digital-now", RealtekSpdif())], candidates));

        Assert.Equal(("analog", AudioMatchTier.LocationByFormFactor), matches["analog-now"]);
        Assert.Equal(("digital", AudioMatchTier.LocationByFormFactor), matches["digital-now"]);
    }

    [Fact]
    public void DriverChange_WithTwoSiblingsOfTheSameFormFactor_IsNotGuessed()
    {
        var front = ("front", Id("Front", AudioFlow.Capture, Realtek, System, new(@"\msft_wave", 1), 4));
        var rear = ("rear", Id("Rear", AudioFlow.Capture, Realtek, System, new(@"\msft_wave", 2), 4));

        Assert.Empty(Resolve(
            [("a", Id("Front", AudioFlow.Capture, Realtek, System, new(@"\wavein3", 65536), 4)),
             ("b", Id("Rear", AudioFlow.Capture, Realtek, System, new(@"\wavein1", 65536), 4))],
            [front, rear]));
    }

    [Fact]
    public void WithoutSlotOrFormFactor_NothingMatches()
    {
        Assert.Empty(Resolve([("now", Id("Mic", hardware: StreamCam))], [("mic", Id("Mic", hardware: StreamCam))]));
    }
}
