using ShadowAI.Hub.Data;
using ShadowAI.Hub.Models;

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

var admin = new AdminStore(folder);
Check("short password refused", !admin.Create("short"));
Check("password set", admin.Create("correct horse battery"));
Check("password cannot be replaced by setup", !admin.Create("another long password"));
Check("verify", admin.Verify("correct horse battery") && !admin.Verify("wrong password here"));

Directory.Delete(folder, true);
Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;
