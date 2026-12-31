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

public class TemplateCoverLetterTests
{
    private const string Resume = """
        Saniya
        saniya@example.com | Toronto
        PROJECTS
        - Built a money transfer REST API in C# and ASP.NET Core with xUnit tests and GitHub Actions
        - Wrote a fraud alert service in Java and Spring Boot that checks each transfer
        EXPERIENCE
        SKILLS
        C#, Java, SQL, Git, REST APIs, unit testing
        • Presented weekly progress to the sales team and wrote clear handover notes for customers
        """;

    [Fact]
    public void One_skill_reads_as_one_skill_and_stays_lower_case()
    {
        var letter = TemplateCoverLetterWriter.Draft(new("BMO", "Junior Developer", "Strong communication is a must.", "Good communication with customers in my sales job", null, "Saniya")).Text;
        Assert.Contains("The posting asks for communication, which is something I have practised", letter);
        Assert.DoesNotContain("these are skills", letter);
    }

    [Fact]
    public void Quotes_resume_lines_that_show_the_skills_and_invents_nothing()
    {
        var letter = TemplateCoverLetterWriter.Draft(new("BMO", "Junior Developer",
            "You will build REST APIs, write unit tests and use version control.", Resume, null, null)).Text;

        Assert.Contains("• Built a money transfer REST API in C# and ASP.NET Core with xUnit tests and GitHub Actions.", letter);
        Assert.DoesNotContain("fraud alert", letter); // no skill from the posting in that line
        Assert.DoesNotContain("@example.com", letter);
        Assert.DoesNotContain("• C#, Java", letter); // a skills list isn't an example
        Assert.EndsWith("[Your name]", letter);
    }

    [Fact]
    public void Concise_letters_leave_out_the_examples()
    {
        var letter = TemplateCoverLetterWriter.Draft(new("BMO", "Dev", "REST APIs", Resume, "concise", "S")).Text;
        Assert.DoesNotContain("•", letter);
    }
}
