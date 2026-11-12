using JobPilot.Api.Services;

namespace JobPilot.Tests;

public class KeywordMatcherTests
{
    [Fact]
    public void Recognises_skills_written_different_ways()
    {
        var skills = SkillCatalog.Extract("Experience with csharp, dotnet core, Postgres and ReactJS.");
        Assert.Equal(new[] { "C#", ".NET", "PostgreSQL", "React" }, skills);
    }

    [Fact]
    public void Does_not_match_skills_inside_other_words()
    {
        // "java" inside "javascript", "go" inside "good", "sql" inside "mysql" must not count.
        var skills = SkillCatalog.Extract("Good JavaScript and MySQL skills");
        Assert.Contains("JavaScript", skills);
        Assert.Contains("MySQL", skills);
        Assert.DoesNotContain("Java", skills);
        Assert.DoesNotContain("SQL", skills);
    }

    [Fact]
    public void Scores_the_share_of_posting_skills_the_resume_covers()
    {
        var result = KeywordResumeMatcher.Analyze(
            resumeText: "React, TypeScript and Node.js developer",
            jobDescription: "Looking for React, TypeScript, Node.js and AWS");

        Assert.Equal(75, result.Score);
        Assert.Equal(new[] { "AWS" }, result.MissingSkills);
        Assert.Single(result.Suggestions);
    }

    [Fact]
    public void Counts_skills_implied_by_the_resume()
    {
        var result = KeywordResumeMatcher.Analyze("Built APIs with ASP.NET Core and PostgreSQL", "Requires .NET and SQL");
        Assert.Equal(100, result.Score);
    }

    [Fact]
    public void Falls_back_to_word_overlap_when_posting_names_no_known_skills()
    {
        var result = KeywordResumeMatcher.Analyze("Forklift certified warehouse associate", "Warehouse associate, forklift certified");
        Assert.Equal(100, result.Score);
    }
}
