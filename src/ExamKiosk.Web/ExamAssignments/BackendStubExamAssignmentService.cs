using System.Collections.Frozen;
using ExamKiosk.Contracts;
using ExamKiosk.Web.ExamAssignments.Models;

namespace ExamKiosk.Web.ExamAssignments;

public sealed class BackendStubExamAssignmentService : IExamAssignmentService
{
    private static readonly FrozenDictionary<string, string> StudentIdsByUpn =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["eleve1@64qxy7vm.onmicrosoft.com"] = "eleve1",
            ["eleve2@64qxy7vm.onmicrosoft.com"] = "eleve2",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, ExamDefinition> ExamsById =
        new[]
        {
            new ExamDefinition(
                "exam1",
                "Mathématiques secondaire 4 — Modélisation financière",
                "calculator"),
            new ExamDefinition(
                "exam2",
                "Sciences secondaire 4 — Analyse de données",
                "chart"),
        }.ToFrozenDictionary(exam => exam.ExamId, StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, ToolDefinition> ToolsById =
        new ToolDefinition[]
        {
            new DesktopToolDefinition(
                "microsoft-word",
                "Microsoft Word",
                "word",
                new DesktopToolConfiguration(
                    [
                        new DesktopExecutableDefinition(
                            "word",
                            "%ProgramFiles%\\Microsoft Office\\root\\Office16\\WINWORD.EXE",
                            "Microsoft.Office.WINWORD.EXE.15"),
                        new DesktopExecutableDefinition(
                            "word-protocol-handler",
                            "%ProgramFiles%\\Microsoft Office\\root\\Office16\\protocolhandler.exe",
                            null),
                    ],
                    new DesktopLaunchTarget(
                        "word",
                        "Microsoft Word",
                        true,
                        true),
                    [],
                    [
                        new ExternalProtocolLaunchRule(
                            "ms-word",
                            ["https://64qxy7vm.sharepoint.com"]),
                    ])),
            new DesktopToolDefinition(
                "windows-calculator",
                "Calculator",
                "calculator",
                new DesktopToolConfiguration(
                    [
                        new PackagedApplicationDefinition(
                            "calculator",
                            "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
                    ],
                    new DesktopLaunchTarget(
                        "calculator",
                        "Calculator",
                        true,
                        true),
                    [],
                    [])),
            new WebToolDefinition(
                "usito-dictionary",
                "Dictionnaire Usito",
                "dictionary",
                new WebToolConfiguration(
                    ["https://usito.usherbrooke.ca/"],
                    new WebLaunchTarget(
                        new Uri("https://usito.usherbrooke.ca/"),
                        "Dictionnaire Usito",
                        true,
                        true),
                    "%SystemRoot%\\System32\\url.dll,0")),
        }.ToFrozenDictionary(tool => tool.ToolId, StringComparer.Ordinal);

    private static readonly string[] ExamSiteAllowedUrls =
    [
        "https://64qxy7vm.sharepoint.com/sites/SiteExam/",
        "https://64qxy7vm.sharepoint.com/_forms/",
        "https://oauth.officeapps.live.com/",
        "https://owl.officeapps.live.com/",
        "https://cac-word-edit.officeapps.live.com/",
        "https://cac-excel.officeapps.live.com/",
        "https://content.lifecycle.office.net/",
        "https://res.cdn.office.net/",
        "https://res-1.cdn.office.net/",
        "https://res-v-sdf.cdn.office.net/",
        "https://res.public.onecdn.static.microsoft/",
    ];

    private static readonly IReadOnlyList<StudentExamAssignment> Assignments =
    [
        new(
            "eleve1-exam1",
            "eleve1",
            "exam1",
            new Uri(
                "https://64qxy7vm.sharepoint.com/sites/SiteExam/Shared%20Documents/Eleve1-Exam1"),
            ExamSiteAllowedUrls,
            ["microsoft-word", "usito-dictionary", "windows-calculator"]),
        new(
            "eleve1-exam2",
            "eleve1",
            "exam2",
            new Uri(
                "https://64qxy7vm.sharepoint.com/sites/SiteExam/Shared%20Documents/Eleve1-Exam2"),
            ExamSiteAllowedUrls,
            []),
        new(
            "eleve2-exam1",
            "eleve2",
            "exam1",
            new Uri(
                "https://64qxy7vm.sharepoint.com/sites/SiteExam/Shared%20Documents/Eleve2-Exam1"),
            ExamSiteAllowedUrls,
            ["microsoft-word"]),
    ];

    public IReadOnlyList<AssignedExam> GetAssignments(string userPrincipalName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userPrincipalName);

        if (!StudentIdsByUpn.TryGetValue(
                userPrincipalName.Trim(),
                out var studentId))
        {
            return [];
        }

        return Assignments
            .Where(assignment => assignment.StudentId == studentId)
            .Select(CreateAssignedExam)
            .ToArray();
    }

    public AssignedExam? GetAssignment(
        string userPrincipalName,
        string assignmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assignmentId);

        return GetAssignments(userPrincipalName)
            .SingleOrDefault(
                assignment => string.Equals(
                    assignment.AssignmentId,
                    assignmentId,
                    StringComparison.Ordinal));
    }

    private static AssignedExam CreateAssignedExam(StudentExamAssignment assignment)
    {
        if (!ExamsById.TryGetValue(assignment.ExamId, out var exam))
        {
            throw new InvalidOperationException(
                $"Assignment '{assignment.AssignmentId}' references unknown exam '{assignment.ExamId}'.");
        }

        var tools = assignment.ToolIds
            .Select(toolId =>
            {
                if (!ToolsById.TryGetValue(toolId, out var tool))
                {
                    throw new InvalidOperationException(
                        $"Assignment '{assignment.AssignmentId}' references unknown tool '{toolId}'.");
                }

                return tool;
            })
            .ToArray();

        return new AssignedExam(
            assignment.AssignmentId,
            exam,
            assignment.ExamTarget,
            assignment.AllowedUrls,
            tools);
    }
}
