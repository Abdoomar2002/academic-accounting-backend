using System.Net;
using System.Net.Http.Json;
using AcademyApi.Features.Catalog;
using AcademyApi.Features.Trainees;
using AcademyApi.Tests.Infrastructure;
using Xunit;

namespace AcademyApi.Tests;

/// <summary>
/// The customizable international-certificate catalog: admin CRUD, the seeded default entry
/// (replacing the old hard-coded certificate), and the registration flow that snapshots the
/// chosen certificate onto the booking.
/// </summary>
public class CertificateTests : IntegrationTestBase
{
    private static Task<List<CertificateTypeDto>> ListAsync(HttpClient c)
        => c.GetFromJsonAsync<List<CertificateTypeDto>>("/api/certificate-types")!;

    [Fact]
    public async Task Default_certificate_is_seeded_with_the_legacy_fees()
    {
        var c = await ClientAsAsync("cs");
        var list = await ListAsync(c);
        var def = Assert.Single(list);
        Assert.Equal("الشهادة الدولية", def.Name);
        Assert.Equal(350m, def.FeeEgp);
        Assert.Equal(7m, def.FeeUsd);
    }

    [Fact]
    public async Task Admin_can_add_edit_and_delete_certificates()
    {
        var admin = await ClientAsAsync("admin");

        var created = await admin.PostAsJsonAsync("/api/certificate-types",
            new { name = "شهادة كامبريدج", feeEgp = 1200m, feeUsd = 25m });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = (await created.Content.ReadFromJsonAsync<CertificateTypeDto>())!;

        (await admin.PutAsJsonAsync($"/api/certificate-types/{dto.Id}",
            new { name = "شهادة كامبريدج الدولية", feeEgp = 1500m, feeUsd = 30m })).EnsureSuccessStatusCode();
        var afterEdit = await ListAsync(admin);
        Assert.Contains(afterEdit, x => x.Name == "شهادة كامبريدج الدولية" && x.FeeEgp == 1500m);

        (await admin.DeleteAsync($"/api/certificate-types/{dto.Id}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(await ListAsync(admin), x => x.Id == dto.Id);
    }

    [Fact]
    public async Task Non_admin_cannot_modify_certificates_but_can_read_them()
    {
        var manager = await ClientAsAsync("manager");
        Assert.NotEmpty(await ListAsync(manager)); // registration needs the list

        var res = await manager.PostAsJsonAsync("/api/certificate-types", new { name = "x", feeEgp = 1m, feeUsd = 1m });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Duplicate_name_and_negative_fee_are_rejected()
    {
        var admin = await ClientAsAsync("admin");
        var dup = await admin.PostAsJsonAsync("/api/certificate-types", new { name = "الشهادة الدولية", feeEgp = 1m, feeUsd = 1m });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        var neg = await admin.PostAsJsonAsync("/api/certificate-types", new { name = "جديدة", feeEgp = -5m, feeUsd = 1m });
        Assert.Equal(HttpStatusCode.BadRequest, neg.StatusCode);
    }

    [Fact]
    public async Task Registration_with_a_chosen_certificate_snapshots_it_on_the_booking()
    {
        var c = await ClientAsAsync("admin");
        var course = await c.FirstCourseIdAsync();
        var cert = (await ListAsync(c)).Single();

        var res = await c.RegisterTraineeAsync(course, null, 5350, 5350, certificateTypeId: cert.Id, certFee: cert.FeeEgp);
        res.EnsureSuccessStatusCode();
        var t = (await res.Content.ReadFromJsonAsync<TraineeDto>())!;

        Assert.True(t.WantsCert);
        Assert.Equal(cert.Id, t.CertificateTypeId);
        Assert.Equal("الشهادة الدولية", t.CertName);
        Assert.Equal(350m, t.CertFee);
    }

    [Fact]
    public async Task Registration_with_unknown_certificate_is_rejected()
    {
        var c = await ClientAsAsync("admin");
        var course = await c.FirstCourseIdAsync();
        var res = await c.RegisterTraineeAsync(course, null, 5000, 5000, certificateTypeId: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_certificate_keeps_the_name_snapshot_on_existing_bookings()
    {
        var admin = await ClientAsAsync("admin");
        var course = await admin.FirstCourseIdAsync();
        var created = await admin.PostAsJsonAsync("/api/certificate-types", new { name = "IBDL", feeEgp = 900m, feeUsd = 20m });
        var cert = (await created.Content.ReadFromJsonAsync<CertificateTypeDto>())!;

        var reg = await admin.RegisterTraineeAsync(course, null, 5900, 5900, certificateTypeId: cert.Id, certFee: 900m);
        var t = (await reg.Content.ReadFromJsonAsync<TraineeDto>())!;

        (await admin.DeleteAsync($"/api/certificate-types/{cert.Id}")).EnsureSuccessStatusCode();

        var after = (await admin.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("IBDL", after.CertName);      // snapshot survives the catalog delete
        Assert.Null(after.CertificateTypeId);      // FK severed by SetNull
        Assert.True(after.WantsCert);
    }

    [Fact]
    public async Task Update_can_switch_or_remove_the_certificate()
    {
        var admin = await ClientAsAsync("admin");
        var course = await admin.FirstCourseIdAsync();
        var def = (await ListAsync(admin)).Single();
        var created = await admin.PostAsJsonAsync("/api/certificate-types", new { name = "PMP", feeEgp = 2000m, feeUsd = 45m });
        var pmp = (await created.Content.ReadFromJsonAsync<CertificateTypeDto>())!;

        var reg = await admin.RegisterTraineeAsync(course, null, 5350, 5350, certificateTypeId: def.Id, certFee: 350m);
        var t = (await reg.Content.ReadFromJsonAsync<TraineeDto>())!;

        // switch to another certificate
        (await admin.PutAsJsonAsync($"/api/trainees/{t.Id}", new { certificateTypeId = pmp.Id, certFee = 2000m }))
            .EnsureSuccessStatusCode();
        var switched = (await admin.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.Equal("PMP", switched.CertName);
        Assert.Equal(2000m, switched.CertFee);

        // remove the certificate entirely (Guid.Empty = clear)
        (await admin.PutAsJsonAsync($"/api/trainees/{t.Id}", new { certificateTypeId = Guid.Empty, certFee = 0m }))
            .EnsureSuccessStatusCode();
        var cleared = (await admin.GetFromJsonAsync<TraineeDto>($"/api/trainees/{t.Id}"))!;
        Assert.False(cleared.WantsCert);
        Assert.Null(cleared.CertName);
        Assert.Equal(0m, cleared.CertFee);
    }
}
