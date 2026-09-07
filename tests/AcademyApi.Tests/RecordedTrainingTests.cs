using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The recorded-training flag describes how the trainee receives the training and is independent
/// from RegistrationType (which describes the registration/group kind) and lifecycle status.
/// </summary>
public class RecordedTrainingTests : IntegrationTestBase
{
    private static async Task<TraineeDto> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TraineeDto>())!;
    }

    private static Task<HttpResponseMessage> RegisterAsync(
        HttpClient client, Guid courseId, Guid? groupId, bool? isRecordedTraining = null,
        string phone = "01070000001")
    {
        var request = new Dictionary<string, object?>
        {
            ["name"] = "Recorded training trainee",
            ["phone1"] = phone,
            ["courseId"] = courseId,
            ["groupId"] = groupId,
            ["currency"] = 0,
            ["totalPrice"] = 1000m,
            ["paidAmount"] = 1000m,
            ["discountPct"] = 0,
            ["wantsCert"] = false,
            ["certFee"] = 0m,
            ["marketerName"] = "Test marketer",
        };
        if (isRecordedTraining is not null)
            request["isRecordedTraining"] = isRecordedTraining.Value;

        return client.PostAsJsonAsync("/api/trainees", request);
    }

    [Fact]
    public async Task Registration_defaults_to_not_recorded_and_list_and_detail_return_it()
    {
        var manager = await ClientAsAsync("manager");
        var trainee = await ReadAsync(await RegisterAsync(manager, await manager.FirstCourseIdAsync(), null));

        Assert.False(trainee.IsRecordedTraining);
        var listed = (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=all"))!
            .Single(t => t.Id == trainee.Id);
        Assert.False(listed.IsRecordedTraining);
        Assert.False((await manager.GetFromJsonAsync<TraineeDto>($"/api/trainees/{trainee.Id}"))!.IsRecordedTraining);
    }

    [Fact]
    public async Task Registration_accepts_true_and_update_can_toggle_the_flag()
    {
        var manager = await ClientAsAsync("manager");
        var trainee = await ReadAsync(await RegisterAsync(
            manager, await manager.FirstCourseIdAsync(), null, true, "01070000002"));
        Assert.True(trainee.IsRecordedTraining);

        var updated = await ReadAsync(await manager.PutAsJsonAsync(
            $"/api/trainees/{trainee.Id}", new { isRecordedTraining = false }));
        Assert.False(updated.IsRecordedTraining);
        Assert.False((await manager.GetFromJsonAsync<TraineeDto>($"/api/trainees/{trainee.Id}"))!.IsRecordedTraining);
    }

    [Fact]
    public async Task Import_preserves_true_and_false_recorded_training_values()
    {
        var manager = await ClientAsAsync("manager");
        var course = (await manager.GetFromJsonAsync<List<CourseDto>>("/api/courses"))!.First().Name;
        var rows = new[]
        {
            new
            {
                name = "Imported recorded trainee", phone = "01070000003", courseName = course,
                totalPrice = 1000m, paidAmount = 0m, isRecordedTraining = true,
            },
            new
            {
                name = "Imported live trainee", phone = "01070000004", courseName = course,
                totalPrice = 1000m, paidAmount = 0m, isRecordedTraining = false,
            },
        };

        var validation = await manager.PostAsJsonAsync("/api/trainees/import/validate", new { rows });
        validation.EnsureSuccessStatusCode();
        Assert.True((await validation.Content.ReadFromJsonAsync<ImportValidationResult>())!.Valid);
        (await manager.PostAsJsonAsync("/api/trainees/import", new { rows })).EnsureSuccessStatusCode();

        var trainees = (await manager.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=all"))!;
        Assert.True(trainees.Single(t => t.Phone1 == "01070000003").IsRecordedTraining);
        Assert.False(trainees.Single(t => t.Phone1 == "01070000004").IsRecordedTraining);
    }

    [Fact]
    public async Task Lifecycle_changes_do_not_clear_recorded_training()
    {
        var manager = await ClientAsAsync("manager");
        var courseId = await manager.FirstCourseIdAsync();
        var groupId = await manager.FirstGroupIdAsync();
        var trainee = await ReadAsync(await RegisterAsync(manager, courseId, groupId, true, "01070000005"));

        (await manager.PostAsJsonAsync($"/api/trainees/{trainee.Id}/postpone",
            new { reason = "Pause", stance = "Returns later" })).EnsureSuccessStatusCode();
        Assert.True((await manager.GetFromJsonAsync<TraineeDto>($"/api/trainees/{trainee.Id}"))!.IsRecordedTraining);

        (await manager.PostAsJsonAsync($"/api/trainees/{trainee.Id}/reassign", new { groupId }))
            .EnsureSuccessStatusCode();
        Assert.True((await manager.GetFromJsonAsync<TraineeDto>($"/api/trainees/{trainee.Id}"))!.IsRecordedTraining);

        (await manager.PostAsJsonAsync($"/api/trainees/{trainee.Id}/withdraw",
            new { stance = "Withdrawn", refundAmount = 0m, refundMethodId = (Guid?)null }))
            .EnsureSuccessStatusCode();
        Assert.True((await manager.GetFromJsonAsync<TraineeDto>($"/api/trainees/{trainee.Id}"))!.IsRecordedTraining);
    }
}
