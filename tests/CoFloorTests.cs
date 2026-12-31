// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using CurveAlign.App.Presentation;
using CurveAlign.Core.Configuration;
using CurveAlign.Core.Domain;
using CurveAlign.Infrastructure.Persistence;
using Xunit;

namespace CurveAlign.Tests;

public sealed class CoFloorTests
{
    [Fact]
    public void FreshSettingsUseLowFloorThroughCalculation()
    {
        var settings = new ProductSettings();
        Assert.Equal(CoFloorPreset.Low, settings.CoFloorPreset);
        Assert.Equal(-20, settings.MinimumCoOffset);
        Assert.Equal(-20, settings.ToAlgorithmSettings().MinimumOffset);
        Assert.Equal(-20, new AlgorithmSettings().MinimumOffset);
    }

    [Theory]
    [InlineData(CoFloorPreset.Low, "low", -30, -20)]
    [InlineData(CoFloorPreset.Medium, "medium", -40, -30)]
    [InlineData(CoFloorPreset.High, "high", -50, -40)]
    public async Task NamedPresetsUseCurrentFloorOnLoadAndImport(
        CoFloorPreset preset, string key, int oldValue, int expected)
    {
        Assert.Equal(expected, SamplingProfiles.CoFloor(preset));
        foreach (var language in new[] { UiLanguage.ZhCn, UiLanguage.English })
            Assert.EndsWith(expected.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new Localizer(language)[key], StringComparison.Ordinal);

        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path,
                $$"""{"co_floor_preset":"{{key}}","minimum_co_offset":{{oldValue}}}""");
            var loaded = await new SettingsStore(path).LoadAsync(CancellationToken.None);
            var imported = SettingsStore.ImportPreferences(path, new ProductSettings());
            foreach (var settings in new[] { loaded, imported })
            {
                Assert.Equal(preset, settings.CoFloorPreset);
                Assert.Equal(expected, settings.ToAlgorithmSettings().MinimumOffset);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(-50)]
    [InlineData(-37)]
    [InlineData(-1)]
    public void CustomValuesStayUnchanged(int offset)
    {
        var settings = new ProductSettings { CoFloorPreset = CoFloorPreset.Custom, MinimumCoOffset = offset };
        settings.Validate();
        Assert.Equal(offset, SamplingProfiles.NormalizeCoFloor(settings).ToAlgorithmSettings().MinimumOffset);
    }

    [Theory]
    [InlineData(-51)]
    [InlineData(0)]
    public void InvalidCustomValuesAreRejected(int offset)
    {
        var settings = new ProductSettings { CoFloorPreset = CoFloorPreset.Custom, MinimumCoOffset = offset };
        Assert.Throws<ArgumentOutOfRangeException>(settings.Validate);
    }
}
