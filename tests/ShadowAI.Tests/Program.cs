using ShadowAI.Hub.Data;
using ShadowAI.Hub.Models;
using ShadowAI.Agent;
using ShadowAI.Hub;
using ShadowAI.Shared;

var folder = Directory.CreateTempSubdirectory("shadowai-test-").FullName;
var failed = 0;

void Check(string what, bool passed)
{
    Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
    if (!passed) failed++;
}

var tools = new ToolStore(folder);
tools.Seed();
var seeded = tools.All();

Check("seed adds tools", seeded.Count > 0);
Check("seeded tools all start in review", seeded.All(t => t.Status == ToolStatus.Review));
Check("subdomain matches", ToolStore.Match(seeded, "www.perplexity.ai")?.Name == "Perplexity");
Check("lookalike does not match", ToolStore.Match(seeded, "notchatgpt.com") is null);
Check("suffix trick does not match", ToolStore.Match(seeded, "chatgpt.com.example.org") is null);
Check("URL is reduced to a host", Domain.Normalize("HTTPS://Chat.Example.com/a?b=1") == "chat.example.com");
Check("bare suffix is refused", Domain.Normalize("com") is null);

var tool = new AiTool { Name = "Test", Domains = ["test.example"] };
Check("add", tools.Save(tool) is null && tool.Id > 0);
Check("duplicate name refused", tools.Save(new AiTool { Name = "test" }) is not null);
Check("duplicate domain refused", tools.Save(new AiTool { Name = "Other", Domains = ["chatgpt.com"] }) is not null);
tool.Status = ToolStatus.Blocked;
Check("status change saves", tools.Save(tool) is null && tools.Find(tool.Id)!.Status == ToolStatus.Blocked);
tools.Delete(tool.Id);
Check("remove frees its domain", tools.Find(tool.Id) is null && tools.Save(new AiTool { Name = "Again", Domains = ["test.example"] }) is null);

Check("list survives a restart", new ToolStore(folder).All().Any(t => t.Name == "Again"));

Check("app path refused", tools.Save(new AiTool { Name = "P", Signatures = [@"C:\Apps\p.exe"] }) is not null);
Check("process name drops only .exe", Processes.ProcessName("Claude.exe") == "Claude" && Processes.ProcessName("python3.12") == "python3.12");

var admin = new AdminStore(folder);
Check("short password refused", !admin.Create("short"));
Check("password set", admin.Create("correct horse battery"));
Check("password cannot be replaced by setup", !admin.Create("another long password"));
Check("verify", admin.Verify("correct horse battery") && !admin.Verify("wrong password here"));

var devices = new DeviceStore(folder);
var token = devices.CreateToken(TimeSpan.FromHours(1));
Check("bad token refused", devices.Enroll(new("nope", "m1", "PC1")).Response is null);
Check("expired token refused", devices.Enroll(new(devices.CreateToken(TimeSpan.FromSeconds(-1)), "m1", "PC1")).Response is null);
var first = devices.Enroll(new(token, "m1", "PC1")).Response!;
Check("device key works", devices.Authenticate(first.DeviceId, first.DeviceKey) is not null);
Check("wrong key refused", devices.Authenticate(first.DeviceId, "bad") is null);
var again = devices.Enroll(new(token, "m1", "PC1")).Response!;
Check("reinstall keeps the slot", again.DeviceId == first.DeviceId && devices.All().Count == 1);
for (var i = 2; i <= 5; i++) devices.Enroll(new(token, "m" + i, "PC" + i));
Check("sixth device refused", devices.Enroll(new(token, "m6", "PC6")).Response is null);
devices.Remove(first.DeviceId);
Check("removed device loses access", devices.Authenticate(again.DeviceId, again.DeviceKey) is null);
Check("removing frees a slot", devices.Enroll(new(token, "m6", "PC6")).Response is not null);

var policy = AgentAccess.PolicyFor(
[
    new AiTool { Name = "A", Status = ToolStatus.Blocked, Domains = ["a.example"] },
    new AiTool { Name = "B", Status = ToolStatus.Review, Domains = ["b.example"], Signatures = ["b"] },
], []);
Check("only blocked domains are sent", policy.BlockedDomains is ["a.example"] && policy.UserBlocks is null);

var users = new UserStore(folder);
AiTool open = new() { Id = 1, Name = "Open", Domains = ["open.example"] }, shut = new() { Id = 2, Name = "Shut", Status = ToolStatus.Blocked, Domains = ["shut.example"] };
Check("no rules, one list for the device", AgentAccess.PolicyFor([open, shut], users.Seen("d1", [@"CORP\ann", @"CORP\bob"])).UserBlocks is null);
users.SetRules(@"corp\ANN", new() { [1] = true, [2] = false });
var split = AgentAccess.PolicyFor([open, shut], users.Seen("d1", [@"CORP\ann", @"CORP\bob"]));
Check("user rule blocks and allows for that user only", split.BlockedDomains is ["shut.example"]
    && split.UserBlocks![@"CORP\ann"] is ["open.example"] && split.UserBlocks[@"CORP\bob"] is ["shut.example"]);
var solo = AgentAccess.PolicyFor([open, shut], users.Seen("d3", [@"CORP\ann"]));
Check("a device only that user uses gets their list", solo.UserBlocks is null && solo.BlockedDomains is ["open.example"]);
users.ForgetDevice("d3");
Check("a device without that user is not split", AgentAccess.PolicyFor([open, shut], users.Seen("d2", [@"CORP\bob"])).UserBlocks is null);
users.ForgetTool(1);
Check("removing a tool removes its rules", !users.Find(@"CORP\ann")!.Rules.ContainsKey(1));
users.ForgetDevice("d1"); users.ForgetDevice("d2");
Check("users without a device or a rule are dropped", users.All() is [{ Name: @"CORP\ann" }]);

List<WatchedTool> watched = [new("Site", [], ["a.example"]), new("Sub", [], ["x.a.example"])];
Check("visit matches the closest site", Visits.Match("https://www.x.a.example/chat?q=1", watched)?.Tool == "Sub"
    && Visits.Match("https://a.example/", watched)?.Tool == "Site" && Visits.Match("https://nota.example/", watched) is null);
Check("service accounts are skipped", Accounts.Linux(["root:x:0:0::/root:/bin/sh", "ann:x:1000:1000::/home/ann:/bin/sh", "nobody:x:65534:0::/:/x", "build:x:3000:1::/b:/sbin/nologin"]) is [{ Name: "ann" }]);

var existing = new Dictionary<string, string> { ["1"] = "set-by-gpo.example", ["2"] = "old.example" };
var (entries, added) = Blocklist.Merge(existing, ["old.example"], ["new.example", "set-by-gpo.example"]);
Check("keeps other entries, swaps its own",
    entries.Count == 2 && entries["1"] == "set-by-gpo.example" && entries["2"] == "new.example" && added is ["new.example"]);
Check("unblocking removes only its own", Blocklist.Merge(entries, added, []).Entries is { Count: 1 } left && left["1"] == "set-by-gpo.example");

var policyFolder = Path.Combine(folder, "policy");
Blocklist.WriteLinux(["a.example"], [policyFolder]);
var written = Path.Combine(policyFolder, "shadowai.json");
Check("Linux policy written", File.ReadAllText(written) == """{"URLBlocklist":["a.example"]}""");
Blocklist.WriteLinux([], [policyFolder]);
Check("Linux policy removed", !File.Exists(written));

var firefoxPath = Path.Combine(folder, "firefox", "policies.json");
var stateFile = new StateFile(Path.Combine(folder, "agent"));
var putBack = new List<string>();
string? Firefox(params string[] domains) => FirefoxPolicy.WriteLinux([.. domains], firefoxPath, stateFile.Load(), stateFile, putBack);
Firefox("a.example");
Check("Firefox policy written", File.ReadAllText(firefoxPath).Contains("*://*.a.example/*"));
Firefox();
Check("Firefox policy removed with its file", !File.Exists(firefoxPath));
const string theirs = """{"policies":{"DisableTelemetry":true,"WebsiteFilter":{"Block":["*://theirs.example/*"]}}}""";
File.WriteAllText(firefoxPath, theirs);
Firefox("a.example");
Firefox("b.example");
Check("a normal change is not reported as tampering", putBack.Count == 0);
var mixed = File.ReadAllText(firefoxPath);
Check("Firefox keeps other settings and swaps its own", mixed.Contains("DisableTelemetry") && mixed.Contains("theirs.example") && mixed.Contains("b.example") && !mixed.Contains("a.example"));
Firefox();
Check("Firefox lifting leaves the rest as it was", System.Text.Json.Nodes.JsonNode.DeepEquals(
    System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(firefoxPath)), System.Text.Json.Nodes.JsonNode.Parse(theirs)));
Firefox("a.example");
File.WriteAllText(firefoxPath, theirs);
Firefox("a.example");
Check("Firefox entries someone removed are put back", putBack is ["Firefox policy"] && File.ReadAllText(firefoxPath).Contains("a.example"));
File.WriteAllText(firefoxPath, "{ broken");
Check("Firefox leaves a broken file alone and says so", Firefox("a.example") is not null && File.ReadAllText(firefoxPath) == "{ broken");

Check("catalog is sound", Catalog.All.Count > 80 && Catalog.All.All(c => Categories.All.Contains(c.Category) && c.Domains.All(d => Domain.Normalize(d) == d) && c.Domains.Count + c.Processes.Count + c.Packages.Count > 0)
    && Catalog.All.SelectMany(c => c.Domains).GroupBy(d => d).All(g => g.Count() == 1) && Catalog.All.GroupBy(c => c.Name.ToLower()).All(g => g.Count() == 1));
Check("AI addresses are spotted", AiGuess.Domain("app.newtool.ai") == "newtool.ai" && AiGuess.Domain("www.free-gpt.example") == "free-gpt.example" && AiGuess.Domain("ai.vendor.example") == "ai.vendor.example" && AiGuess.Domain("x.shop.com.ai") == "shop.com.ai");
Check("ordinary addresses are not", new[] { "mail.example", "email.example", "paint.example", "egypt.example", "thai.example", "ai", "com.ai" }.All(h => AiGuess.Domain(h) is null));
Check("guesses skip what was set aside", Visits.Guess("https://app.newtool.ai/", [])?.Tool == "newtool.ai" && Visits.Guess("https://app.newtool.ai/", ["newtool.ai"]) is null && Visits.Guess("https://app.newtool.ai/", null) is null);

var finds = new ToolStore(Path.Combine(folder, "finds"));
finds.Seed();
Check("known tools are watched before they are listed", finds.Watched().Any(w => w.Name == "Midjourney") && finds.All().All(t => t.Name != "Midjourney"));
Check("first use puts a known tool in review", finds.Discover("Midjourney") && finds.All().Single(t => t.Name == "Midjourney") is { Status: ToolStatus.Review, Found: Found.Known, Domains: ["midjourney.com"] });
Check("so does a site that looks like AI", finds.Discover("newtool.ai") && finds.All().Single(t => t.Name == "newtool.ai").Found == Found.Guess);
Check("a device cannot add anything else", !finds.Discover("bank.example") && !finds.Discover("Made up") && !finds.Discover(""));
finds.Delete(finds.All().Single(t => t.Name == "Midjourney").Id);
finds.Delete(finds.All().Single(t => t.Name == "newtool.ai").Id);
Check("ignored tools stay away", !finds.Discover("Midjourney") && !finds.Discover("newtool.ai") && finds.Watched().All(w => w.Name != "Midjourney"));
finds.WatchAgain(i => i.Name == "Midjourney");
Check("until they are watched again", finds.Discover("Midjourney"));
Check("or added by hand", finds.Save(new AiTool { Name = "New tool", Domains = ["newtool.ai"] }) is null && finds.AllIgnored().Count == 0);
var kept = finds.All().Single(t => t.Name == "Midjourney"); kept.Status = ToolStatus.Approved; finds.Save(kept);
Check("an edit keeps how it was found", finds.Find(kept.Id)!.Found == Found.Known);

var live = Path.Combine(folder, "live");
var liveTools = new ToolStore(live); liveTools.Seed();
new AdminStore(live).Create("correct horse battery");
var backup = new Backup(live, Path.Combine(live, "backups"));
var sealedCopy = backup.Encrypted("a long passphrase");
Check("a backup does not show its content", !System.Text.Encoding.Latin1.GetString(sealedCopy).Contains("tools.json"));
liveTools.Save(new AiTool { Name = "Added later", Domains = ["later.example"] });
Check("wrong passphrase is refused", backup.PrepareRestore(sealedCopy, "another passphrase") is not null);
Check("a damaged backup is refused", backup.PrepareRestore([.. sealedCopy[..^1], (byte)(sealedCopy[^1] ^ 1)], "a long passphrase") is not null && backup.PrepareRestore([1, 2, 3], "") is not null && backup.PrepareRestore("SHADOWAI1abc"u8.ToArray(), "x") is not null);
Backup.ApplyRestore(live);
Check("a refused backup changes nothing", new ToolStore(live).All().Any(t => t.Name == "Added later"));
Check("a good one waits for a restart", backup.PrepareRestore(sealedCopy, "a long passphrase") is null && new ToolStore(live).All().Any(t => t.Name == "Added later"));
Backup.ApplyRestore(live);
Check("then it is in place, with the old files kept", new ToolStore(live).All() is { Count: 9 } back && back.All(t => t.Name != "Added later")
    && new AdminStore(live).Verify("correct horse battery") && Directory.EnumerateDirectories(live, "before-restore-*").Count() == 1);
Directory.CreateDirectory(backup.Folder);
for (var i = 1; i <= 20; i++) File.WriteAllText(Path.Combine(backup.Folder, $"shadowai-2020-01-{i:00}.zip"), "");
backup.RunDaily();
var daily = Directory.GetFiles(backup.Folder).Order().ToList();
Check("daily backup is made and old ones go", daily.Count == Backup.Kept && daily[^1].Contains($"{DateTime.Now:yyyy-MM-dd}") && backup.Problem is null);
Check("a daily backup restores without a passphrase", backup.PrepareRestore(File.ReadAllBytes(daily[^1]), "") is null);
using (var evil = new MemoryStream())
{
    using (var z = new System.IO.Compression.ZipArchive(evil, System.IO.Compression.ZipArchiveMode.Create, true)) foreach (var n in new[] { "admin.json", "tools.json", "../evil.json" }) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("{}");
    Check("a backup with a strange path is refused", backup.PrepareRestore(evil.ToArray(), "") is not null);
}

Check("runners are known", new[] { "/usr/bin/node", "python3.12", @"C:\py\python.exe", "bun" }.All(Launch.IsRunner) && !new[] { "/usr/bin/nodemon", "pythonista", "claude" }.Any(Launch.IsRunner));
Check("the script is found past options", Launch.Script(["node", "--no-warnings", "-r", "x.js", "/a/codex.js", "secret prompt"]) == "/a/codex.js" && Launch.Script(["python3", "-m", "aider.main", "--key", "k"]) == "aider" && Launch.Script(["bun", "run", "x.ts"]) == "x.ts");
Check("inline code has no script", Launch.Script(["node", "-e", "require('aider')"]) is null && Launch.Script(["python3", "-c", "import aider"]) is null && Launch.Script(["node"]) is null);
Check("packages match by folder", Launch.InPackage("/usr/lib/node_modules/@openai/codex/bin/codex.js", ["@openai/codex"]) && Launch.InPackage(@"C:\Users\a\AppData\Roaming\npm\node_modules\@openai\codex\bin\codex.js", ["@openai/codex"]) && Launch.InPackage("aider", ["aider"]));
Check("lookalike packages do not", !Launch.InPackage("/x/node_modules/@openai/codex-other/a.js", ["@openai/codex"]) && !Launch.InPackage("/home/a/aider/notes.py", ["aider"]));
Check("commands lose their ending", Launch.Command("/usr/local/bin/aider") == "aider" && Launch.Command(@"C:\x\aider.py") == "aider");
Check("known app names are watched for listed tools", finds.Watched().Single(w => w.Name == "ChatGPT").Processes.Contains("ChatGPT") && finds.Watched().Single(w => w.Name == "GitHub Copilot").Processes.Contains("copilot"));
Check("packages follow a renamed tool", finds.Save(new AiTool { Name = "Our Claude", Domains = ["api.anthropic.com"], Id = finds.All().Single(t => t.Name == "Claude Code").Id }) is null
    && finds.Watched().Count(w => w.Packages?.Contains("@anthropic-ai/claude-code") == true) == 1 && finds.Watched().Single(w => w.Name == "Our Claude").Packages!.Count == 1);

var auditFolder = Path.Combine(folder, "audit");
var audit = new AuditLog(auditFolder);
audit.Add("Set ChatGPT to Blocked"); audit.AddView("Opened the log of sally"); audit.AddView("Opened the log of sally");
Check("admin log keeps actions and holds repeat views", audit.All() is [{ Action: "Opened the log of sally" }, { Action: "Set ChatGPT to Blocked", Who: "admin" }]);
File.AppendAllText(Path.Combine(auditFolder, AuditLog.FileName), "{\"Time\":\"cut");
new AuditLog(auditFolder).Add("After a crash");
Check("a cut off line costs nothing else", new AuditLog(auditFolder).All() is { Count: 3 } entries2 && entries2[0].Action == "After a crash");
var older = Path.Combine(folder, "older.jsonl"); File.Copy(Path.Combine(auditFolder, AuditLog.FileName), older);
new AuditLog(auditFolder).Add("Done after the backup");
AuditLog.Merge(older, Path.Combine(auditFolder, AuditLog.FileName));
Check("a restore keeps both admin logs", new AuditLog(auditFolder).All() is { Count: 4 } both && both[0].Action == "Done after the backup");

var logs = Path.Combine(folder, "logs");
var at = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
new JsonFile<List<StoredEvent>>(Path.Combine(logs, "events.json")).Write([new("PC1", at, "ChatGPT", "troy", "Visited chatgpt.com in Firefox")]);
var eventLog = new EventLog(logs);
Check("the old log moves over", eventLog.All() is [{ User: "troy" }] && !File.Exists(Path.Combine(logs, "events.json")));
eventLog.Add([new("PC2", at.AddDays(1), "Claude", "sally", "Visited claude.ai in Edge", true), new("PC1", at.AddDays(2), "Claude", "TROY", "=cmd, \"x\""), new("PC1", at, "Block put back", "", "Hosts file")]);
File.AppendAllText(Path.Combine(logs, "events.jsonl"), "{\"Device\":\"cut");
var reread = new EventLog(logs).All();
Check("the log survives a restart and a cut off line", reread.Count == 4 && new EventLog(logs).All().Count == 4);
var clusters = Cluster.From(reread);
Check("one cluster per person, devices last", clusters is [{ Person: "TROY", Events.Count: 2 }, { Person: "sally", Events.Count: 1 }, { Person: "" }]);
var csv = System.Text.Encoding.UTF8.GetString(Export.Csv(clusters[0].Events));
Check("an export holds one person only, with formulas made safe", !csv.Contains("sally") && csv.Contains("\"'=cmd, \"\"x\"\"\"") && csv.Split("\r\n").Length == 4);
var day = DateOnly.FromDateTime(at.AddDays(1).LocalDateTime);
Check("export dates include both ends", Export.Between(reread, day, day).Single().User == "sally");
Check("export file name is safe", Export.FileName(@"CORP\sally/..").StartsWith("shadowai-CORP-sally-..-"));

var fleet = new DeviceStore(Path.Combine(folder, "fleet"));
var one = fleet.Enroll(new(fleet.CreateToken(TimeSpan.FromHours(1)), "m1", "PC1")).Response!.DeviceId;
string? Report(string build, string? error = null) => fleet.CheckIn(one, new([], null, "linux", build, error), _ => "NEW");
Check("no update until an admin asks", Report("OLD") is null);
fleet.StartUpdate(_ => true);
Check("then the device is told", Report("OLD") == "NEW");
Check("a failed update is not repeated", Report("OLD", "bad") is null && Report("OLD") is null && fleet.All()[0].UpdateError == "bad");
fleet.StartUpdate(_ => true);
Check("a finished update clears itself", Report("NEW") is null && fleet.All()[0] is { Updating: false, UpdateError: null });

var hostsPath = Path.Combine(folder, "hosts");
const string original = "127.0.0.1 localhost\n1.2.3.4 a.example\n";
File.WriteAllText(hostsPath, original);
bool HostsApply(params string[] domains) => Hosts.Apply([.. domains], hostsPath, stateFile.Load(), stateFile);
Check("hosts block goes first and is not tampering", !HostsApply("a.example") && File.ReadAllText(hostsPath).StartsWith("0.0.0.0 a.example www.a.example #"));
Check("hosts left alone when right", !HostsApply("a.example"));
File.WriteAllText(hostsPath, "9.9.9.9 a.example\n" + File.ReadAllText(hostsPath));
Check("a line placed above ours is noticed and loses", HostsApply("a.example") && File.ReadAllText(hostsPath).StartsWith("0.0.0.0 a.example"));
File.WriteAllText(hostsPath, original);
Check("hosts lines someone removed are put back", HostsApply("a.example"));
Check("hosts goes back to how it was", !HostsApply() && File.ReadAllText(hostsPath) == original);
Check("hosts keeps Windows line ends", Hosts.Merge(Hosts.Merge("a b\r\nc d\r\n", ["x.example"]), []) == "a b\r\nc d\r\n");

Directory.Delete(folder, true);
Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;
