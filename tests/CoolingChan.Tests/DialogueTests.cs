using CoolingChan.Brain;
using CoolingChan.Core;
using CoolingChan.Hardware;
using Xunit;

namespace CoolingChan.Tests;

[Collection(SharedStateCollection.Name)]
public class DialogueTests
{
    [Fact]
    public void Sleepy_lines_cycle_independently_and_survive_repainting_and_translation()
    {
        var dialogue = new Dialogue();
        var sleepy = new Decision(DateTime.Now, Mood.Sleepy, "d.sleepy", [42, 40, 25, 30], default, false);
        var seen = new HashSet<string>();
        var oldLanguage = Strings.Spanish ? "es" : "en";
        try
        {
            Strings.Init("es");
            string? first = null;
            for (int i = 0; i < 8; i++)
            {
                var decision = dialogue.Choose(sleepy);
                var text = Dialogue.Text(decision);
                first ??= text;
                Assert.True(seen.Add(text));
                Assert.Contains("25%", text);
                Assert.Contains("30%", text);
                dialogue.Choose(sleepy with { Key = "d.up" });
                Strings.Init("en");
                Assert.NotEqual(text, Dialogue.Text(decision));
                Strings.Init("es");
                Assert.Equal(text, Dialogue.Text(decision));
            }
            Assert.Equal(first, Dialogue.Text(dialogue.Choose(sleepy)));
        }
        finally { Strings.Init(oldLanguage); }
    }

    [Fact]
    public void Profile_names_follow_the_language_of_the_displayed_line()
    {
        var dialogue = new Dialogue();
        var decision = new Decision(DateTime.Now, Mood.Happy, "d.perf", [PerfMode.Quiet], default, true);
        var oldLanguage = Strings.Spanish ? "es" : "en";
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var line = dialogue.Choose(decision);
                Strings.Init("es");
                Assert.Contains("Silencioso", Dialogue.Text(line));
                Strings.Init("en");
                Assert.Contains("Quiet", Dialogue.Text(line));
            }
        }
        finally { Strings.Init(oldLanguage); }
    }
}
