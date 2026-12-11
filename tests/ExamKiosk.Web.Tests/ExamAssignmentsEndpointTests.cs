using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using ExamKiosk.Contracts;
using ExamKiosk.Web.Authentication;
using ExamKiosk.Web.Controllers.Models;
using ExamKiosk.Web.ExamAssignments;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamKiosk.Web.Tests;

public sealed class ExamAssignmentsEndpointTests
{
    [Theory]
    [InlineData("eleve1@64qxy7vm.onmicrosoft.com", "eleve1-exam1", "exam1", "Eleve1-Exam1")]
    [InlineData("eleve1@64qxy7vm.onmicrosoft.com", "eleve1-exam2", "exam2", "Eleve1-Exam2")]
    [InlineData("eleve2@64qxy7vm.onmicrosoft.com", "eleve2-exam1", "exam1", "Eleve2-Exam1")]
    public void Assignments_UseConfiguredSharePointTargets(
        string userPrincipalName,
        string assignmentId,
        string examId,
        string target)
    {
        var assignment = new BackendStubExamAssignmentService()
            .GetAssignment(userPrincipalName, assignmentId);

        Assert.NotNull(assignment);
        Assert.Equal(examId, assignment.Exam.ExamId);
        Assert.Equal(
            new Uri($"https://64qxy7vm.sharepoint.com/sites/SiteExam/Shared%20Documents/{target}"),
            assignment.ExamTarget);
    }

    [Fact]
    public async Task Get_WhenAnonymous_ReturnsUnauthorizedWithoutRedirect()
    {
        await using var application = CreateApplication(authenticated: false);
        using var client = application.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/v1/exam-assignments");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Get_WhenUpnClaimIsMissing_ReturnsForbidden()
    {
        await using var application = CreateApplication(
            authenticated: true,
            userPrincipalName: null);
        using var client = application.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/v1/exam-assignments");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(AssignedExamCases))]
    public async Task Get_ReturnsOnlyAuthenticatedStudentsAssignments(
        string userPrincipalName,
        string[] expectedAssignmentIds,
        string[][] expectedToolIds)
    {
        await using var application = CreateApplication(
            authenticated: true,
            userPrincipalName);
        using var client = application.CreateClient();

        var response = await client.GetAsync("/api/v1/exam-assignments");
        var assignments = await response.Content
            .ReadFromJsonAsync<ExamAssignmentResponse[]>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(assignments);
        Assert.Equal(
            expectedAssignmentIds,
            assignments.Select(assignment => assignment.AssignmentId));
        Assert.Equal(expectedToolIds.Length, assignments.Length);
        for (var index = 0; index < expectedToolIds.Length; index++)
        {
            Assert.Equal(
                expectedToolIds[index],
                assignments[index].Tools.Select(tool => tool.Id));
        }
    }

    [Fact]
    public async Task Get_MatchesUpnCaseInsensitively()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "ELEVE1@64QXY7VM.ONMICROSOFT.COM");
        using var client = application.CreateClient();

        var assignments = await client.GetFromJsonAsync<ExamAssignmentResponse[]>(
            "/api/v1/exam-assignments");

        Assert.Equal(
            ["eleve1-exam1", "eleve1-exam2"],
            assignments!.Select(assignment => assignment.AssignmentId));
    }

    [Fact]
    public async Task Get_DoesNotExposeProfileEnforcementData()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve2@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();

        var response = await client.GetAsync("/api/v1/exam-assignments");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("sharePoint", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("64qxy7vm.sharepoint.com", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("path", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("appUserModelId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("requiredWebDestinations", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Get_ReturnsConfiguredExamAndToolDisplayData()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve2@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();

        var assignments = await client.GetFromJsonAsync<ExamAssignmentResponse[]>(
            "/api/v1/exam-assignments");

        var assignment = Assert.Single(assignments!);
        Assert.Equal("exam1", assignment.Exam.Id);
        Assert.Equal(
            "Mathématiques secondaire 4 — Modélisation financière",
            assignment.Exam.Title);
        Assert.Equal("calculator", assignment.Exam.Icon);
        Assert.Equal(
            ["Microsoft Word"],
            assignment.Tools.Select(tool => tool.DisplayName));
        Assert.Equal(
            ["word"],
            assignment.Tools.Select(tool => tool.Icon));
    }

    [Fact]
    public async Task StartSession_CreatesStartingSessionWithEffectiveProfile()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve1@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();
        var antiforgeryToken = await GetAntiforgeryTokenAsync(client);

        using var response = await PostStartSessionAsync(
            client,
            "eleve1-exam1",
            antiforgeryToken);
        var json = await response.Content.ReadAsStringAsync();
        var session = await response.Content.ReadFromJsonAsync<ExamSession>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("\"state\":\"starting\"", json);
        Assert.NotNull(session);
        Assert.NotEqual(Guid.Empty, session.SessionId);
        Assert.Equal(ExamSessionState.Starting, session.State);
        Assert.Equal("eleve1-exam1", session.Profile.AssignmentId);
        Assert.Equal(
            ["microsoft-word", "usito-dictionary", "windows-calculator"],
            session.Profile.Tools.Select(tool => tool.ToolId));
        var wordRule = Assert.Single(session.Profile.ExternalProtocolLaunchRules);
        Assert.Equal("ms-word", wordRule.Protocol);
        Assert.Equal(["https://64qxy7vm.sharepoint.com"], wordRule.AllowedOrigins);
        Assert.Equal(
            "eleve1@64qxy7vm.onmicrosoft.com",
            session.Profile.Student.UserPrincipalName);
        Assert.Equal(
            new Uri(
                "https://64qxy7vm.sharepoint.com/sites/SiteExam/Shared%20Documents/Eleve1-Exam1"),
            session.Profile.Exam.ExamTarget);
        Assert.Equal(
            [
                "https://login.microsoftonline.com/",
                "https://64qxy7vm.sharepoint.com/sites/SiteExam/Shared%20Documents/Eleve1-Exam1",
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
                "https://usito.usherbrooke.ca/",
            ],
            session.Profile.AllowedUrls);
    }

    [Fact]
    public async Task StartSession_IncludesDesktopToolAllowedUrls()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve2@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();
        var antiforgeryToken = await GetAntiforgeryTokenAsync(client);

        using var response = await PostStartSessionAsync(
            client,
            "eleve2-exam1",
            antiforgeryToken);
        var session = await response.Content.ReadFromJsonAsync<ExamSession>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(session);
        Assert.DoesNotContain("ms-word:*", session.Profile.AllowedUrls);
        var rule = Assert.Single(
            session.Profile.ExternalProtocolLaunchRules);
        Assert.Equal("ms-word", rule.Protocol);
        Assert.Equal(
            ["https://64qxy7vm.sharepoint.com"],
            rule.AllowedOrigins);
        var word = Assert.IsType<DesktopToolDefinition>(
            session.Profile.Tools.Single(
                tool => tool.ToolId == "microsoft-word"));
        Assert.Contains(
            word.Configuration.Applications,
            application => application is DesktopExecutableDefinition
            {
                ApplicationId: "word-protocol-handler",
                Path: "%ProgramFiles%\\Microsoft Office\\root\\Office16\\protocolhandler.exe",
            });
    }

    [Fact]
    public async Task StartSession_WhenStudentAlreadyHasSession_ReplacesIt()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve1@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();
        var antiforgeryToken = await GetAntiforgeryTokenAsync(client);

        using var firstResponse = await PostStartSessionAsync(
            client,
            "eleve1-exam1",
            antiforgeryToken);
        var firstSession = await firstResponse.Content
            .ReadFromJsonAsync<ExamSession>();
        using var secondResponse = await PostStartSessionAsync(
            client,
            "eleve1-exam2",
            antiforgeryToken);
        var replacementSession = await secondResponse.Content
            .ReadFromJsonAsync<ExamSession>();

        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondResponse.StatusCode);
        Assert.NotEqual(firstSession?.SessionId, replacementSession?.SessionId);
        Assert.Equal(
            "eleve1-exam2",
            replacementSession?.Profile.AssignmentId);
    }

    [Fact]
    public async Task StartSession_WithoutAntiforgeryToken_ReturnsBadRequest()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve1@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();

        using var response = await client.PostAsync(
            "/api/v1/exam-assignments/eleve1-exam1/sessions",
            content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task StartSession_WhenAssignmentBelongsToAnotherStudent_ReturnsNotFound()
    {
        await using var application = CreateApplication(
            authenticated: true,
            "eleve1@64qxy7vm.onmicrosoft.com");
        using var client = application.CreateClient();
        var antiforgeryToken = await GetAntiforgeryTokenAsync(client);

        using var response = await PostStartSessionAsync(
            client,
            "eleve2-exam1",
            antiforgeryToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void UpnResolver_FallsBackToStandardUpnClaim()
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(ClaimTypes.Upn, " eleve1@64qxy7vm.onmicrosoft.com ")],
                AssignmentAuthenticationHandler.SchemeName));

        var userPrincipalName = AuthenticatedUpnResolver.Resolve(principal);

        Assert.Equal("eleve1@64qxy7vm.onmicrosoft.com", userPrincipalName);
    }

    public static TheoryData<string, string[], string[][]> AssignedExamCases =>
        new()
        {
            {
                "eleve1@64qxy7vm.onmicrosoft.com",
                ["eleve1-exam1", "eleve1-exam2"],
                [["microsoft-word", "usito-dictionary", "windows-calculator"], []]
            },
            {
                "eleve2@64qxy7vm.onmicrosoft.com",
                ["eleve2-exam1"],
                [["microsoft-word"]]
            },
            {
                "eleve3@64qxy7vm.onmicrosoft.com",
                [],
                []
            },
            {
                "eleve4@64qxy7vm.onmicrosoft.com",
                [],
                []
            },
            {
                "unknown@64qxy7vm.onmicrosoft.com",
                [],
                []
            },
            {
                "eleve1@jqdev.onmicrosoft.com",
                [],
                []
            },
        };

    private static async Task<string> GetAntiforgeryTokenAsync(
        HttpClient client)
    {
        var html = await client.GetStringAsync("/exams");
        var input = Regex.Match(
            html,
            """<input[^>]*name="__RequestVerificationToken"[^>]*>""");
        Assert.True(input.Success, "The exams page did not contain an antiforgery token.");

        var value = Regex.Match(input.Value, "value=\"([^\"]+)\"");
        Assert.True(value.Success, "The antiforgery input did not contain a value.");
        return WebUtility.HtmlDecode(value.Groups[1].Value);
    }

    private static Task<HttpResponseMessage> PostStartSessionAsync(
        HttpClient client,
        string assignmentId,
        string antiforgeryToken)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/exam-assignments/{assignmentId}/sessions");
        request.Headers.Add("X-XSRF-TOKEN", antiforgeryToken);
        return client.SendAsync(request);
    }

    private static WebApplicationFactory<Program> CreateApplication(
        bool authenticated,
        string? userPrincipalName = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            HomePageTests.ConfigureTestEntraSettings(builder);
            builder.ConfigureTestServices(services =>
            {
                services
                    .AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme =
                            AssignmentAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme =
                            AssignmentAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<
                        AssignmentAuthenticationOptions,
                        AssignmentAuthenticationHandler>(
                        AssignmentAuthenticationHandler.SchemeName,
                        options =>
                        {
                            options.Authenticated = authenticated;
                            options.UserPrincipalName = userPrincipalName;
                        });
            });
        });
    }

    private sealed class AssignmentAuthenticationOptions
        : AuthenticationSchemeOptions
    {
        public bool Authenticated { get; set; }

        public string? UserPrincipalName { get; set; }
    }

    private sealed class AssignmentAuthenticationHandler(
        IOptionsMonitor<AssignmentAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AssignmentAuthenticationOptions>(
            options,
            logger,
            encoder)
    {
        internal const string SchemeName = "AssignmentTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Options.Authenticated)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, "test-student"),
            };
            if (Options.UserPrincipalName is not null)
            {
                claims.Add(new("preferred_username", Options.UserPrincipalName));
            }

            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);

            return Task.FromResult(AuthenticateResult.Success(ticket));
        }

        protected override Task HandleChallengeAsync(
            AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status302Found;
            Response.Headers.Location = "/identity-provider";
            return Task.CompletedTask;
        }
    }

    private sealed record ExamAssignmentResponse(
        string AssignmentId,
        ExamResponse Exam,
        ToolResponse[] Tools);

    private sealed record ExamResponse(
        string Id,
        string Title,
        string Icon);

    private sealed record ToolResponse(
        string Id,
        string DisplayName,
        string Icon);
}
