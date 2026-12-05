using System.Net;
using System.Text;
using System.Text.Json;
using IflabGrader.Core.Config;
using IflabGrader.Infrastructure.Moodle;
using Microsoft.Extensions.Logging.Abstractions;

namespace IflabGrader.Tests.Infrastructure;

public sealed class MoodleRepositoriesTests
{
    private sealed class SequencedHttpHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.ToString(), body));
            return responder(request, body);
        }
    }

    private static MoodleSettings CreateSettings() => new()
    {
        BaseUrl = "https://praktikum-iflab.gunadarma.ac.id",
        Username = "50421544",
        Password = "secret",
        Endpoints = new MoodleEndpoints
        {
            LoginPath = "/login/index.php",
            AjaxServicePath = "/lib/ajax/service.php",
            AssignViewPath = "/mod/assign/view.php",
            PluginFilePath = "/pluginfile.php"
        }
    };

    [Fact]
    public async Task SubmitGrade_DoubleEncodesJsonFormDataAndSucceedsOnEmptyArray()
    {
        var handler = new SequencedHttpHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/login/index.php") && req.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<input name=\"logintoken\" value=\"tok123\" />")
                };
            }

            if (url.Contains("/login/index.php") && req.Method == HttpMethod.Post)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"sesskey\":\"sess999\"}")
                };
            }

            if (url.Contains("info=core_get_fragment"))
            {
                var fragHtml = """
                    <form class="gradeform">
                      <input type="hidden" name="id" value="41552" />
                      <input type="hidden" name="sesskey" value="sess999" />
                      <input type="hidden" name="_qf__mod_assign_grade_form_4667" value="1" />
                      <input type="text" name="grade" value="" />
                      <textarea name="assignfeedbackcomments_editor[text]"></textarea>
                      <input type="hidden" name="sendstudentnotifications" value="false" />
                    </form>
                    """;
                var json = JsonSerializer.Serialize(new[] { new { error = false, data = new { html = fragHtml } } });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            if (url.Contains("info=mod_assign_submit_grading_form"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[{\"error\":false,\"data\":[]}]", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var session = new MoodleSessionManager(http, CreateSettings(), NullLogger<MoodleSessionManager>.Instance);
        var rpc = new MoodleRpcClient(session, NullLogger<MoodleRpcClient>.Instance);
        var gradingRepo = new MoodleGradingRepository(rpc, NullLogger<MoodleGradingRepository>.Instance);

        await gradingRepo.SubmitGradeAsync(11743, 74386, 4667, 8, "Bagus", false);

        var submitReq = handler.Requests.Single(r => r.Url.Contains("info=mod_assign_submit_grading_form"));
        using var doc = JsonDocument.Parse(submitReq.Body!);
        var jsonFormData = doc.RootElement[0].GetProperty("args").GetProperty("jsonformdata").GetString()!;
        Assert.StartsWith("\"", jsonFormData);
        Assert.EndsWith("\"", jsonFormData);
        var innerForm = JsonSerializer.Deserialize<string>(jsonFormData)!;
        Assert.Contains("grade=8", innerForm);
        Assert.Contains("sendstudentnotifications=false", innerForm);
    }

    [Fact]
    public async Task SubmitGrade_ThrowsWhenMoodleReturnsValidationErrorsArray()
    {
        var handler = new SequencedHttpHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/login/index.php") && req.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<input name=\"logintoken\" value=\"tok1\" />") };
            if (url.Contains("/login/index.php") && req.Method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"sesskey\":\"sess1\"}") };
            if (url.Contains("info=core_get_fragment"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"error\":false,\"data\":{\"html\":\"<form><input name='grade' value=''/></form>\"}}]") };
            if (url.Contains("info=mod_assign_submit_grading_form"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"error\":false,\"data\":[{\"item\":\"grade\",\"warningcode\":\"invalid\"}]}]") };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var session = new MoodleSessionManager(http, CreateSettings(), NullLogger<MoodleSessionManager>.Instance);
        var rpc = new MoodleRpcClient(session, NullLogger<MoodleRpcClient>.Instance);
        var gradingRepo = new MoodleGradingRepository(rpc, NullLogger<MoodleGradingRepository>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gradingRepo.SubmitGradeAsync(11743, 74386, 4667, 8, "Bagus", false));
    }

    [Fact]
    public async Task HtmlParser_ExtractsGradingTableFilesLateStatusAndGrade()
    {
        var html = """
            <table class="generaltable">
              <tbody>
                <tr id="mod_assign_grading_r0">
                  <td><input type="checkbox" name="selectedusers" value="4667" /></td>
                  <td class="c4"><div class="submissionstatussubmitted">Submitted for grading</div><div class="latesubmission">2 hours 10 mins late</div></td>
                  <td class="c5"><input name="quickgrade_4667" value="" /></td>
                  <td><a href="/pluginfile.php/74386/assignsubmission_file/submission_files/99/Rifaldhi_ACT1.pdf">Rifaldhi_ACT1.pdf</a></td>
                </tr>
              </tbody>
            </table>
            """;

        var rows = await MoodleHtmlParser.ParseGradingTableAsync(html, "https://praktikum-iflab.gunadarma.ac.id");
        Assert.True(rows.ContainsKey(4667));
        Assert.False(rows[4667].HasMoodleGrade);
        Assert.True(rows[4667].IsLate);
        Assert.Single(rows[4667].SubmissionFiles);
        Assert.Equal("Rifaldhi_ACT1.pdf", rows[4667].SubmissionFiles[0].FileName);
    }
}
