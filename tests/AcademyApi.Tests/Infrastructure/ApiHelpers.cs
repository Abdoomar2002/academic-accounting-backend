using System.Net.Http.Json;
using AcademyApi.Features.Catalog;

namespace AcademyApi.Tests.Infrastructure;

public static class ApiHelpers
{
    public record GroupBrief(Guid Id, string Name);

    public static async Task<Guid> FirstCourseIdAsync(this HttpClient c)
        => (await c.GetFromJsonAsync<List<CourseDto>>("/api/courses"))!.First().Id;

    public static async Task<Guid> FirstGroupIdAsync(this HttpClient c)
        => (await c.GetFromJsonAsync<List<GroupBrief>>("/api/groups"))!.First().Id;

    public static async Task<TransferMethodDto> FirstTransferMethodAsync(this HttpClient c)
        => (await c.GetFromJsonAsync<List<TransferMethodDto>>("/api/transfer-methods"))!.First();

    public static Task<HttpResponseMessage> RegisterTraineeAsync(
        this HttpClient c, Guid courseId, Guid? groupId, decimal total, decimal paid,
        string? due = null, string phone = "01000000001", string name = "متدرب اختبار",
        Guid? transferMethodId = null, Guid? certificateTypeId = null, decimal certFee = 0m,
        object? csShares = null)
        => c.PostAsJsonAsync("/api/trainees", new
        {
            csShares,
            name,
            phone1 = phone,
            phone2 = (string?)null,
            courseId,
            groupId,
            transferMethodId,
            currency = 0, // Egp
            totalPrice = total,
            paidAmount = paid,
            discountPct = 0,
            wantsCert = certificateTypeId is not null,
            certFee,
            certificateTypeId,
            marketerName = "منى",
            csName = (string?)null,
            notes = (string?)null,
            installmentDueDate = due,
        });
}
