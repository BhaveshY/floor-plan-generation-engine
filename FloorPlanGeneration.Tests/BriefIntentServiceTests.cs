using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FloorPlanGeneration.Web;
using Xunit;

namespace FloorPlanGeneration.Tests
{
    public sealed class BriefIntentServiceTests
    {
        [Theory]
        [InlineData("codex")]
        [InlineData("claude")]
        public async Task ReaderUsesOnlyTheChosenSignedInProvider(string provider)
        {
            if (OperatingSystem.IsWindows()) return;
            DirectoryInfo scratch = Directory.CreateTempSubdirectory("reader test ");
            try
            {
                string path = Path.Combine(scratch.FullName, "fake reader");
                await File.WriteAllTextAsync(path, """
                    #!/bin/sh
                    case "$1" in
                      login) test "$2" = status && exit 0; exit 2 ;;
                      auth) test "$2" = status && echo '{"loggedIn":true}' && exit 0; exit 2 ;;
                      exec) kind=codex ;;
                      --print) kind=claude ;;
                      *) exit 13 ;;
                    esac
                    test -z "$(ls -A)" || exit 14
                    head -c 262144 /dev/zero >&2
                    text="$(cat)"
                    case "$text" in
                      *private-failure*) echo 'private-failure' >&2; exit 9 ;;
                      *impossible-count*) result='{"dwelling":"single","bedrooms":9}' ;;
                      *invalid-response*) result='not-json' ;;
                      *unresolved-item*) result='{"dwelling":"single","unresolved":["penthouse pool"]}' ;;
                      *checked-apartment*) result='{"dwelling":"single","width":12,"depth":10,"bedrooms":3}' ;;
                      *) exit 15 ;;
                    esac
                    if test "$kind" = codex; then
                      while test "$1" != "--output-last-message"; do test "$#" -gt 0 || exit 16; shift; done
                      printf '%s' "$result" > "$2"
                      echo "unrelated stdout"
                    else
                      printf '{"is_error":false,"result":"%s"}' "$(echo "$result" | sed 's/"/\\"/g')"
                    fi
                    """);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                List<string> logs = new List<string>();
                BriefIntentService service = new BriefIntentService(provider, path, null, logs.Add);
                using CancellationTokenSource cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                BriefStatus state = await service.StatusAsync(cancel.Token);
                Assert.Equal(provider, Assert.Single(state.Providers));
                Assert.Equal("disabled", state.Connections.Single(c => c.Name != provider).Status);
                BriefParseOutcome parsed = await service.ParseAsync("checked-apartment", cancel.Token, provider);
                Assert.True(parsed.Ok, parsed.Message);
                Assert.Equal(3, parsed.Intent.Bedrooms);
                Assert.Equal(12, parsed.Intent.Width);
                string other = provider == "codex" ? "claude" : "codex";
                Assert.Equal("disabled", (await service.ParseAsync("checked-apartment", cancel.Token, other)).Error);
                Assert.Equal("out_of_range", (await service.ParseAsync("impossible-count", cancel.Token)).Error);
                Assert.Equal("unparseable", (await service.ParseAsync("invalid-response", cancel.Token)).Error);
                Assert.Equal("unresolved", (await service.ParseAsync("unresolved-item", cancel.Token)).Error);
                Assert.Equal("cli_failed", (await service.ParseAsync("private-failure", cancel.Token)).Error);
                Assert.DoesNotContain("private-failure", string.Join("", logs));
                Assert.Contains("code 9", string.Join("", logs));
                await File.WriteAllTextAsync(path, "#!/bin/sh\nexit 1\n");
                Assert.False((await service.StatusAsync(cancel.Token)).Available);
                Assert.Equal("signed_out", (await service.ParseAsync("checked-apartment", cancel.Token)).Error);
            }
            finally { scratch.Delete(true); }
        }

        [Fact]
        public async Task DisabledReaderDoesNotStartASubprocess()
        {
            BriefIntentService service = new BriefIntentService("off", null, null);
            Assert.False((await service.StatusAsync(default)).Available);
            Assert.Equal("disabled", (await service.ParseAsync("brief", default, "claude")).Error);
            Assert.Equal("unknown", (await service.ParseAsync("brief", default, "custom")).Error);
        }

        [Fact]
        public void ExtractJsonObject_FindsFirstBalancedObjectInFreeText()
        {
            string text = "Sure! Here is the JSON:\n```json\n{ \"width\": 24, \"mix\": { \"studio\": 70 } }\n```\nDone.";
            string json = BriefIntentService.ExtractJsonObject(text);
            Assert.Equal("{ \"width\": 24, \"mix\": { \"studio\": 70 } }", json);
        }

        [Fact]
        public void ExtractJsonObject_IsStringAware()
        {
            string text = "{ \"understood\": [\"brace } inside\", \"escape \\\" quote\"] } trailing";
            string json = BriefIntentService.ExtractJsonObject(text);
            Assert.Equal("{ \"understood\": [\"brace } inside\", \"escape \\\" quote\"] }", json);
        }

        [Fact]
        public void ExtractJsonObject_ReturnsNullWhenNoObjectExists()
        {
            Assert.Null(BriefIntentService.ExtractJsonObject("no json here"));
            Assert.Null(BriefIntentService.ExtractJsonObject("{ unbalanced"));
            Assert.Null(BriefIntentService.ExtractJsonObject(null));
        }

        [Fact]
        public void Sanitize_ClampsValuesToBuildableRanges()
        {
            BriefIntent raw = new BriefIntent
            {
                Width = 4000.0,
                Depth = 1.0,
                Corridor = 9.0,
                MinUnit = 500.0,
                Variants = 99,
                Strictness = "BALANCED",
                Template = "L_SHAPED",
                Mix = new Dictionary<string, double> { { "Studio", 250.0 }, { "1-bed", 30.0 }, { "penthouse", 20.0 } }
            };

            BriefIntent intent = BriefIntentService.Sanitize(raw);

            Assert.Equal(200.0, intent.Width);
            Assert.Equal(8.0, intent.Depth);
            Assert.Equal(2.6, intent.Corridor);
            Assert.Equal(50.0, intent.MinUnit);
            Assert.Equal(20, intent.Variants);
            Assert.Equal("balanced", intent.Strictness);
            Assert.Equal("l-shaped-core", intent.Template);
            Assert.Equal(100.0, intent.Mix["studio"]);
            Assert.Equal(30.0, intent.Mix["one_bed"]);
            Assert.False(intent.Mix.ContainsKey("penthouse"));
        }

        [Fact]
        public void Sanitize_DropsUnknownEnumsAndEmptyCollections()
        {
            BriefIntent raw = new BriefIntent
            {
                Strictness = "chaotic",
                Template = "hexagonal",
                Mix = new Dictionary<string, double> { { "loft", 100.0 } },
                Understood = new List<string> { "   ", "" }
            };

            BriefIntent intent = BriefIntentService.Sanitize(raw);

            Assert.Null(intent.Strictness);
            Assert.Null(intent.Template);
            Assert.Null(intent.Mix);
            Assert.Null(intent.Understood);
        }

        [Fact]
        public void Sanitize_TruncatesAndLimitsUnderstoodLabels()
        {
            List<string> labels = new List<string>();
            for (int i = 0; i < 12; i++)
            {
                labels.Add("label-" + i + "-" + new string('x', 100));
            }

            BriefIntent intent = BriefIntentService.Sanitize(new BriefIntent { Understood = labels });

            Assert.Equal(8, intent.Understood.Count);
            Assert.All(intent.Understood, label => Assert.True(label.Length <= 60));
        }

        [Fact]
        public void Sanitize_NullInputYieldsEmptyIntent()
        {
            BriefIntent intent = BriefIntentService.Sanitize(null);
            Assert.Null(intent.Width);
            Assert.Null(intent.Mix);
            Assert.Null(intent.Template);
        }
    }
}
