using Pelican4Ever.Core.Server;
using Xunit;

namespace Pelican4Ever.Tests;

public class HostEventDispositionSheetTests
{
    private static HostEventFingerprint Earthquake() => new()
    {
        Source = HostEpisodeSource.FarmEvent,
        EventType = "SoundInTheNightEvent",
        NightEvent = HostNightEventKind.Earthquake,
        MenuKind = HostBlockingMenuKind.DialogueBox,
        Owner = HostEventOwner.Host
    };

    [Fact]
    public void DefaultSheet_IsValidAndCoversTheEarthquake()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            HostEventDispositionSheetParser.DefaultJson,
            "default");

        Assert.True(result.Ok);
        HostEventDispositionRule? rule = result.Sheet!.Find(Earthquake());
        Assert.NotNull(rule);
        Assert.Equal(nameof(HostEventDisposition.ConfirmNativeNotice), rule!.Disposition);
        Assert.Equal("vanilla.night.earthquake", rule.Id);
    }

    [Fact]
    public void DefaultSheet_ProtectsUnknownEvents()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            HostEventDispositionSheetParser.DefaultJson,
            "default");

        Assert.Null(result.Sheet!.Find(new HostEventFingerprint
        {
            Source = HostEpisodeSource.MenuOnly,
            MenuKind = HostBlockingMenuKind.NamingMenu
        }));
        Assert.Equal(nameof(HostEventDisposition.Protect), result.Sheet.DefaultDisposition);
    }

    [Fact]
    public void DefaultSheet_CoversInformativeDialogueButNotQuestions()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            HostEventDispositionSheetParser.DefaultJson,
            "default");

        HostEventDispositionRule? informative = result.Sheet!.Find(new HostEventFingerprint
        {
            Source = HostEpisodeSource.CurrentEvent,
            MenuKind = HostBlockingMenuKind.DialogueBox,
            IsQuestion = false
        });
        Assert.NotNull(informative);
        Assert.Equal("vanilla.dialogue.informative", informative!.Id);

        Assert.Null(result.Sheet.Find(new HostEventFingerprint
        {
            Source = HostEpisodeSource.CurrentEvent,
            MenuKind = HostBlockingMenuKind.DialogueBox,
            IsQuestion = true,
            QuestionKey = "cave"
        }));
    }

    [Fact]
    public void OnTimeout_ForceExitWithoutRisk_IsRejected()
    {
        const string json = """
        {
          "FormatVersion": 1,
          "Rules": [
            {
              "Id": "x",
              "Match": { "MenuKind": "DialogueBox" },
              "Disposition": "Protect",
              "OnTimeout": "ForceExitEvent"
            }
          ]
        }
        """;

        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(json, "test");
        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("OnTimeout"));
    }

    [Fact]
    public void UnknownMatchEnum_IsRejected()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"Rules\":[{\"Id\":\"x\",\"Match\":{\"MenuKind\":\"TeleportMenu\"},\"Disposition\":\"Protect\"}]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("MenuKind"));
    }

    [Fact]
    public void UnknownDefaultDisposition_IsRejected()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"DefaultDisposition\":\"Teleport\",\"Rules\":[]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("DefaultDisposition"));
    }

    [Fact]
    public void NullMatch_IsRejected()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"Rules\":[{\"Id\":\"x\",\"Match\":null,\"Disposition\":\"Protect\"}]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("Match"));
    }

    [Fact]
    public void DispositionNames_AreCaseInsensitive()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"Rules\":[{\"Id\":\"x\",\"Match\":{\"MenuKind\":\"dialoguebox\"},\"Disposition\":\"protect\"}]}",
            "test");

        Assert.True(result.Ok);
    }

    [Fact]
    public void DefaultSheet_CoversShippingAndLetter()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            HostEventDispositionSheetParser.DefaultJson,
            "default");

        Assert.Equal("vanilla.shipping", result.Sheet!.Find(new HostEventFingerprint
        {
            MenuKind = HostBlockingMenuKind.ShippingMenu
        })!.Id);
        Assert.Equal("vanilla.letter", result.Sheet.Find(new HostEventFingerprint
        {
            MenuKind = HostBlockingMenuKind.LetterViewerMenu
        })!.Id);
    }

    [Fact]
    public void InvalidJson_FailsClosed()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse("{ no es json", "test");

        Assert.False(result.Ok);
        Assert.Null(result.Sheet);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void UnsupportedFormatVersion_IsRejected()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":2,\"Rules\":[]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("FormatVersion"));
    }

    [Fact]
    public void DuplicateRuleId_IsRejected()
    {
        const string json = """
        {
          "FormatVersion": 1,
          "Rules": [
            { "Id": "a", "Match": { "MenuKind": "DialogueBox" }, "Disposition": "Protect" },
            { "Id": "a", "Match": { "MenuKind": "ShippingMenu" }, "Disposition": "Protect" }
          ]
        }
        """;

        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(json, "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("duplicado"));
    }

    [Fact]
    public void RuleWithoutMatch_IsRejected()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"Rules\":[{\"Id\":\"x\",\"Match\":{},\"Disposition\":\"Protect\"}]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("Match"));
    }

    [Fact]
    public void UnknownDisposition_IsRejected()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"Rules\":[{\"Id\":\"x\",\"Match\":{\"MenuKind\":\"DialogueBox\"},\"Disposition\":\"Teleport\"}]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("Desconocida") || error.Contains("desconocida"));
    }

    [Fact]
    public void ForceExitEvent_RequiresAcknowledgeRisk()
    {
        const string withoutRisk = """
        {"FormatVersion":1,"Rules":[{"Id":"x","Match":{"MenuKind":"DialogueBox"},"Disposition":"ForceExitEvent"}]}
        """;
        const string withRisk = """
        {"FormatVersion":1,"Rules":[{"Id":"x","Match":{"MenuKind":"DialogueBox"},"Disposition":"ForceExitEvent","AcknowledgeRisk":true}]}
        """;

        Assert.False(HostEventDispositionSheetParser.Parse(withoutRisk, "test").Ok);
        Assert.True(HostEventDispositionSheetParser.Parse(withRisk, "test").Ok);
    }

    [Fact]
    public void DefaultDisposition_CannotBeDestructive()
    {
        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(
            "{\"FormatVersion\":1,\"DefaultDisposition\":\"ForceExitEvent\",\"Rules\":[]}",
            "test");

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("DefaultDisposition"));
    }

    [Fact]
    public void FirstMatchingRuleWins()
    {
        const string json = """
        {
          "FormatVersion": 1,
          "Rules": [
            { "Id": "first", "Match": { "MenuKind": "DialogueBox" }, "Disposition": "AdvanceDialogue" },
            { "Id": "second", "Match": { "MenuKind": "DialogueBox" }, "Disposition": "SkipEvent" }
          ]
        }
        """;

        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(json, "test");
        HostEventDispositionRule? rule = result.Sheet!.Find(new HostEventFingerprint { MenuKind = HostBlockingMenuKind.DialogueBox });

        Assert.Equal("first", rule!.Id);
    }

    [Fact]
    public void MatchByQuestionKey_IsExactAndCaseInsensitive()
    {
        const string json = """
        {
          "FormatVersion": 1,
          "Rules": [
            { "Id": "pet", "Match": { "QuestionKey": "pet", "IsQuestion": true }, "Disposition": "Protect" }
          ]
        }
        """;

        HostEventDispositionSheetLoadResult result = HostEventDispositionSheetParser.Parse(json, "test");
        Assert.NotNull(result.Sheet!.Find(new HostEventFingerprint { QuestionKey = "PET", IsQuestion = true }));
        Assert.Null(result.Sheet.Find(new HostEventFingerprint { QuestionKey = "cave", IsQuestion = true }));
    }

    [Fact]
    public void Resolve_UsesMatchingRuleOrDefaultDisposition_ADR0017()
    {
        const string json = """
        {
          "FormatVersion": 1,
          "DefaultDisposition": "AdvanceDialogue",
          "Rules": [
            { "Id": "quake", "Match": { "NightEvent": "Earthquake" }, "Disposition": "ConfirmNativeNotice" }
          ]
        }
        """;
        HostEventDispositionSheet sheet = HostEventDispositionSheetParser.Parse(json, "test").Sheet!;

        Assert.Equal(HostEventDisposition.ConfirmNativeNotice, sheet.Resolve(Earthquake(), out HostEventDispositionRule? rule));
        Assert.Equal("quake", rule!.Id);

        var unmatched = new HostEventFingerprint { Source = HostEpisodeSource.MenuOnly, MenuKind = HostBlockingMenuKind.DialogueBox };
        Assert.Equal(HostEventDisposition.AdvanceDialogue, sheet.Resolve(unmatched, out HostEventDispositionRule? none));
        Assert.Null(none);
    }

    [Fact]
    public void Resolve_FallsBackToProtect_WhenDefaultIsMissingOrDestructive_ADR0017()
    {
        var unmatched = new HostEventFingerprint { Source = HostEpisodeSource.MenuOnly };

        HostEventDispositionSheet defaults = HostEventDispositionSheetParser.Parse(
            HostEventDispositionSheetParser.DefaultJson, "default").Sheet!;
        Assert.Equal(HostEventDisposition.Protect, defaults.Resolve(unmatched, out _));

        var forged = new HostEventDispositionSheet { DefaultDisposition = nameof(HostEventDisposition.ForceExitEvent) };
        Assert.Equal(HostEventDisposition.Protect, forged.Resolve(unmatched, out _));
    }
}
