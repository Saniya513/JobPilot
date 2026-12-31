using System.Text.RegularExpressions;

namespace JobPilot.Api.Services;

/// <summary>
/// Known skills and the different ways people write them, used by the keyword matcher.
/// The first entry of each array is the display name.
/// </summary>
public static class SkillCatalog
{
    private static readonly string[][] Skills =
    [
        ["C#", "c#", "csharp", "c sharp"],
        [".NET", ".net", "dotnet", ".net core", ".net 8", ".net 6"],
        ["ASP.NET Core", "asp.net core", "asp.net", "aspnet"],
        ["Entity Framework", "entity framework", "ef core", "entity framework core"],
        ["Java", "java"],
        ["Spring", "spring boot", "spring"],
        ["Python", "python"],
        ["Django", "django"],
        ["Flask", "flask"],
        ["FastAPI", "fastapi"],
        ["JavaScript", "javascript", "js", "es6"],
        ["TypeScript", "typescript", "ts"],
        ["React", "react", "react.js", "reactjs"],
        ["Next.js", "next.js", "nextjs"],
        ["Angular", "angular"],
        ["Vue", "vue", "vue.js", "vuejs"],
        ["Node.js", "node.js", "nodejs", "node"],
        ["Express", "express", "express.js", "expressjs"],
        ["HTML", "html", "html5"],
        ["CSS", "css", "css3", "tailwind", "sass"],
        ["SQL", "sql"],
        ["PostgreSQL", "postgresql", "postgres"],
        ["MySQL", "mysql"],
        ["SQL Server", "sql server", "mssql", "t-sql", "tsql"],
        ["Oracle", "oracle", "pl/sql", "plsql"],
        ["SQLite", "sqlite"],
        ["MongoDB", "mongodb", "mongo"],
        ["Redis", "redis"],
        ["REST APIs", "rest", "restful", "rest api", "rest apis"],
        ["GraphQL", "graphql"],
        ["Git", "git", "github", "gitlab"],
        ["Version Control", "version control", "version controls", "source control", "version control systems"],
        ["Docker", "docker", "containers"],
        ["Kubernetes", "kubernetes", "k8s"],
        ["Cloud Computing", "cloud computing", "cloud", "cloud platforms", "cloud services", "cloud-based", "cloud native", "cloud-native"],
        ["AWS", "aws", "amazon web services"],
        ["Azure", "azure"],
        ["GCP", "gcp", "google cloud"],
        ["CI/CD", "ci/cd", "github actions", "jenkins", "azure devops"],
        ["Linux", "linux", "bash"],
        ["Unit Testing", "unit testing", "unit tests", "unit test", "xunit", "nunit", "jest", "junit", "pytest"],
        ["Testing & QA", "quality assurance", "qa", "software testing", "testing", "test automation", "automated testing",
            "automated tests", "integration testing", "integration tests", "manual testing", "test cases"],
        ["Test-Driven Development", "test driven development", "test-driven development", "tdd"],
        ["Agile", "agile", "scrum", "kanban"],
        ["Machine Learning", "machine learning", "ml"],
        ["LLMs", "llm", "llms", "large language models", "openai", "claude", "gemini", "generative ai", "genai"],
        ["Microservices", "microservices", "microservice", "microservice architecture"],
        ["Application Integration", "application integration", "applications integration", "system integration",
            "systems integration", "system and technology integration", "api integration", "api integrations", "third-party integrations"],
        ["Software Development Lifecycle", "sdlc", "software development lifecycle", "software development life cycle",
            "system development lifecycle", "system development life cycle", "systems development life cycle"],
        ["Requirements Analysis", "requirements analysis", "requirements gathering", "business requirements",
            "technical requirements", "user requirements", "technical specifications"],
        ["Data Structures & Algorithms", "data structures", "algorithms", "data structures and algorithms"],
        ["Object-Oriented Programming", "object-oriented programming", "object oriented programming", "object-oriented", "object oriented", "oop"],
        ["Design Patterns", "design patterns", "solid principles", "mvc"],
        ["Secure Coding", "secure coding", "application security", "security requirements", "security standards", "owasp"],
        ["Troubleshooting", "troubleshooting", "troubleshoot", "troubleshooting skills", "debugging", "debug", "debugs"],
        ["Documentation", "documentation", "technical writing", "technical documentation"],
        ["Power BI", "power bi", "powerbi"],
        ["Excel", "excel"],
        ["Jira", "jira"],
        ["Communication", "communication skills", "communication", "written communication", "verbal communication", "communicate"],
        ["Teamwork", "teamwork", "team skills", "team player", "collaboration", "collaborate", "collaborative", "cross-functional teams"],
        ["Problem Solving", "problem solving", "problem-solving", "solve problems", "solving problems", "analytical skills", "analytical thinking"],
        ["Adaptability", "adaptability", "adaptable", "learning agility", "quick learner", "eager to learn", "desire to learn"],
    ];

    /// <summary>Skills that show you also know another one: ASP.NET Core experience is .NET experience.</summary>
    private static readonly Dictionary<string, string[]> Implies = new()
    {
        ["ASP.NET Core"] = [".NET", "C#"],
        ["Entity Framework"] = [".NET"],
        ["Next.js"] = ["React", "JavaScript"],
        ["React"] = ["JavaScript"],
        ["TypeScript"] = ["JavaScript"],
        ["Express"] = ["Node.js"],
        ["Spring"] = ["Java"],
        ["Django"] = ["Python"],
        ["Flask"] = ["Python"],
        ["FastAPI"] = ["Python"],
        ["PostgreSQL"] = ["SQL"],
        ["MySQL"] = ["SQL"],
        ["SQL Server"] = ["SQL"],
        ["Oracle"] = ["SQL"],
        ["SQLite"] = ["SQL"],
        ["Git"] = ["Version Control"],
        ["AWS"] = ["Cloud Computing"],
        ["Azure"] = ["Cloud Computing"],
        ["GCP"] = ["Cloud Computing"],
        ["Unit Testing"] = ["Testing & QA"],
        ["Test-Driven Development"] = ["Unit Testing", "Testing & QA"],
    };

    // General skills read better in lower case inside a sentence ("asks for testing and quality assurance").
    private static readonly Dictionary<string, string> SentencePhrases = new()
    {
        ["Communication"] = "communication", ["Teamwork"] = "teamwork", ["Problem Solving"] = "problem solving",
        ["Adaptability"] = "adaptability", ["Troubleshooting"] = "troubleshooting", ["Documentation"] = "documentation",
        ["Testing & QA"] = "testing and quality assurance", ["Unit Testing"] = "unit testing",
        ["Test-Driven Development"] = "test-driven development", ["Cloud Computing"] = "cloud computing",
        ["Version Control"] = "version control", ["Application Integration"] = "application integration",
        ["Software Development Lifecycle"] = "the software development lifecycle", ["Requirements Analysis"] = "requirements analysis",
        ["Data Structures & Algorithms"] = "data structures and algorithms", ["Object-Oriented Programming"] = "object-oriented programming",
        ["Design Patterns"] = "design patterns", ["Secure Coding"] = "secure coding", ["Microservices"] = "microservices",
        ["Machine Learning"] = "machine learning", ["Agile"] = "Agile", ["REST APIs"] = "REST APIs",
    };

    /// <summary>How a skill reads in the middle of a sentence.</summary>
    public static string Phrase(string skill) => SentencePhrases.TryGetValue(skill, out var phrase) ? phrase : skill;

    /// <summary>The skills in the text plus the ones they imply. Used for the resume side of a match.</summary>
    public static HashSet<string> ExtractWithImplied(string text)
    {
        var found = Extract(text).ToHashSet();
        foreach (var skill in found.ToList())
            if (Implies.TryGetValue(skill, out var implied)) found.UnionWith(implied);
        return found;
    }

    private static readonly (string Name, Regex Pattern)[] Compiled = Skills
        .Select(aliases => (aliases[0], BuildPattern(aliases.Skip(1))))
        .ToArray();

    // Aliases may contain symbols like '#', '.', '/', so plain \b word boundaries don't work.
    // A skill matches when it isn't directly touching other letters or digits
    // (and isn't the tail of a dotted name, so "node.js" doesn't also count as "js").
    private static Regex BuildPattern(IEnumerable<string> aliases) => new(
        @"(?<![a-z0-9.])(" + string.Join("|", aliases.OrderByDescending(a => a.Length).Select(Regex.Escape)) + @")(?![a-z0-9#+])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Skills mentioned in the text, in the order they first appear.
    /// A mention that sits inside a longer skill's mention is ignored, so "SQL Server" doesn't also count as "SQL".
    /// </summary>
    public static List<string> Extract(string text)
    {
        var hits = Compiled
            .SelectMany(s => s.Pattern.Matches(text).Select(m => (s.Name, Start: m.Index, End: m.Index + m.Length)))
            .ToList();

        return hits
            .Where(h => !hits.Any(o => o.Name != h.Name && o.Start <= h.Start && o.End >= h.End && o.End - o.Start > h.End - h.Start))
            .OrderBy(h => h.Start)
            .Select(h => h.Name)
            .Distinct()
            .ToList();
    }
}
