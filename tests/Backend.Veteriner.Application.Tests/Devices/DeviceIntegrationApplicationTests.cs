using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Imaging;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Devices;

/// <summary>ADR-059: köprü anahtarı biçimi, izin bağları, cihaz değerlerinin lab sonucuna çevrilmesi ve DICOM modalite eşlemesi.</summary>
public sealed class DeviceIntegrationApplicationTests
{
    [Fact]
    public void Bridge_Key_Should_Use_Own_Marker_And_Fit_Entity_Columns()
    {
        var generated = DeviceBridgeAuth.KeyFormat.Generate();

        generated.Prefix.Should().StartWith("vtb_").And.HaveLength(DeviceBridge.PrefixLength);
        generated.Hash.Should().HaveCount(DeviceBridge.SecretHashLength);
        DeviceBridgeAuth.KeyFormat.TryGetPrefix(generated.PlainText, out var prefix).Should().BeTrue();
        prefix.Should().Be(generated.Prefix);
    }

    [Fact]
    public void Bridge_Key_And_External_Api_Key_Should_Not_Cross()
    {
        var bridgeKey = DeviceBridgeAuth.KeyFormat.Generate().PlainText;
        var apiKey = Application.ExternalApi.ApiKeySecret.Generate().PlainText;

        Application.ExternalApi.ApiKeySecret.TryGetPrefix(bridgeKey, out _).Should().BeFalse();
        DeviceBridgeAuth.KeyFormat.TryGetPrefix(apiKey, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Admin", true, true)]
    [InlineData("Owner", true, true)]
    [InlineData("ClinicAdmin", true, true)]
    [InlineData("Veteriner", false, true)]
    [InlineData("Sekreter", false, false)]
    public void Device_Permissions_Should_Follow_Role_Bindings(string role, bool manageBridges, bool manageResults)
    {
        RolePermissionBindings.Map[role].Contains(PermissionCatalog.DeviceBridges.Manage).Should().Be(manageBridges);
        RolePermissionBindings.Map[role].Contains(PermissionCatalog.DeviceResults.Manage).Should().Be(manageResults);
    }

    [Fact]
    public void Catalog_Should_Define_Device_Permissions()
    {
        PermissionCatalog.All.Should().Contain(p => p.Code == PermissionCatalog.DeviceBridges.Manage);
        PermissionCatalog.All.Should().Contain(p => p.Code == PermissionCatalog.DeviceResults.Manage);
    }

    [Fact]
    public void ToLabResult_Should_Make_Numeric_Lines_And_Keep_Everything_Else_As_Text()
    {
        var parsed = new DeviceLabParsed(
        [
            new DeviceLabLine("WBC", "WBC", "12,5", "10^9/L", "6.0-17.0", "N"),
            new DeviceLabLine(null, "HGB", "15.1", "g/dL", "12-18", null),
            new DeviceLabLine("Morfoloji", null, "Anizositoz +", null, null, null),
            new DeviceLabLine("wbc", null, "13", null, null, null),
            new DeviceLabLine(null, null, "1", null, null, null),
        ], "Cihaz notu");

        var content = DeviceLabContent.ToLabResult(parsed);

        content.Lines.Select(l => (l.ParameterName, l.Value)).Should().Equal(("WBC", 12.5m), ("HGB", 15.1m));
        content.Lines[0].ReferenceLow.Should().Be(6.0m);
        content.Lines[0].ReferenceHigh.Should().Be(17.0m);
        content.ResultText.Should().Contain("Morfoloji").And.Contain("Anizositoz +").And.Contain("wbc").And.EndWith("Cihaz notu");
    }

    [Fact]
    public void Parsed_Content_Should_Round_Trip()
    {
        var parsed = new DeviceLabParsed([new DeviceLabLine("PLT", "PLT", "250", "10^9/L", "200-500", null)], null);

        DeviceLabContent.Deserialize(DeviceLabContent.Serialize(parsed)).Lines.Should().ContainSingle().Which.Should().Be(parsed.Lines[0]);
        DeviceLabContent.Deserialize(null).Lines.Should().BeEmpty();
    }

    [Theory]
    [InlineData("4.0-10.0", 4.0, 10.0)]
    [InlineData("4,0 - 10,0", 4.0, 10.0)]
    [InlineData("-2-3", -2.0, 3.0)]
    [InlineData("<5", null, 5.0)]
    [InlineData(">2", 2.0, null)]
    [InlineData("10-4", null, null)]
    [InlineData("normal", null, null)]
    public void ParseRange_Should_Read_Common_Forms(string range, double? low, double? high)
    {
        var (l, h) = DeviceLabContent.ParseRange(range);

        l.Should().Be(low is null ? null : (decimal)low.Value);
        h.Should().Be(high is null ? null : (decimal)high.Value);
    }

    [Theory]
    [InlineData("CR", ImagingModality.XRay)]
    [InlineData("DX", ImagingModality.XRay)]
    [InlineData("US", ImagingModality.Ultrasound)]
    [InlineData("CT", ImagingModality.CT)]
    [InlineData("XX", ImagingModality.Other)]
    [InlineData(null, ImagingModality.Other)]
    public void Dicom_Modality_Should_Map_To_Imaging_Modality(string? dicom, ImagingModality expected)
        => DicomModalityMap.ToImaging(dicom).Should().Be(expected);
}
