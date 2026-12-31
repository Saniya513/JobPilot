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

    [Fact]
    public void Recognises_general_skills_and_their_variations()
    {
        var skills = SkillCatalog.Extract(
            "Quality Assurance and Testing. Cloud computing. Test Driven Development. Applications Integration. " +
            "Applies version controls. Troubleshooting. System Development Lifecycle. Analytical and problem solving skills. " +
            "Collaboration & team skills. Translates user needs into technical specifications.");
        foreach (var expected in new[] { "Testing & QA", "Cloud Computing", "Test-Driven Development", "Application Integration",
                     "Version Control", "Troubleshooting", "Software Development Lifecycle", "Problem Solving", "Teamwork", "Requirements Analysis" })
            Assert.Contains(expected, skills);
    }

    [Fact]
    public void Tools_count_for_the_general_skill()
    {
        var result = KeywordResumeMatcher.Analyze("Used Git, xUnit tests and Azure", "Version control, testing and cloud experience");
        Assert.Equal(100, result.Score);
    }

    [Fact]
    public void Says_when_a_score_rests_on_few_skills()
    {
        var thin = KeywordResumeMatcher.Analyze("Good communication", "Communication and microservices");
        Assert.Contains("rough guide", thin.Summary);

        var full = KeywordResumeMatcher.Analyze("C#", "C#, SQL, Git, Docker, Azure and React");
        Assert.DoesNotContain("rough guide", full.Summary);
    }
}
