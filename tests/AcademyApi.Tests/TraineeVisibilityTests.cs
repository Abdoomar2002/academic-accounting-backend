using System.Net.Http.Json;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>Customer-service staff may only ever see their own bookings (enforced server-side).</summary>
public class TraineeVisibilityTests : IntegrationTestBase
{
    [Fact]
    public async Task Cs_sees_only_their_own_bookings()
    {
        // a manager registers a booking (owned by the manager)
        var mgr = await ClientAsAsync("manager");
        var (course, group) = (await mgr.FirstCourseIdAsync(), await mgr.FirstGroupIdAsync());
        await mgr.RegisterTraineeAsync(course, group, 5000, 5000, name: "متدرب المدير");

        // a CS user registers their own booking
        var cs = await ClientAsAsync("cs");
        await cs.RegisterTraineeAsync(course, group, 5000, 5000, name: "متدرب الخدمة", phone: "01000000777");

        var csList = (await cs.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=all"))!;
        Assert.All(csList, t => Assert.Equal("متدرب الخدمة", t.Name)); // never the manager's booking

        var mgrList = (await mgr.GetFromJsonAsync<List<TraineeDto>>("/api/trainees?status=all"))!;
        Assert.Contains(mgrList, t => t.Name == "متدرب المدير");
        Assert.Contains(mgrList, t => t.Name == "متدرب الخدمة"); // manager sees everyone
    }
}
