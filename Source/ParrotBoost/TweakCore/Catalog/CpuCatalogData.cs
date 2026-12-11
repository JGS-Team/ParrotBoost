// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ParrotTweak.Models;

namespace ParrotTweak.Catalog;

public static class CpuCatalogData
{
    public static IReadOnlyList<CpuCatalogEntry> Entries { get; } = [
        new CpuCatalogEntry("AMD", "AMD Ryzen 5 5600X", "Zen 3", 6, 12, true, false, 1),
        new CpuCatalogEntry("AMD", "AMD Ryzen 7 5800X3D", "Zen 3 / 3D V-Cache", 8, 16, true, false, 1),
        new CpuCatalogEntry("AMD", "AMD Ryzen 7 7800X3D", "Zen 4 / 3D V-Cache", 8, 16, true, false, 1),
        new CpuCatalogEntry("AMD", "AMD Ryzen 9 7900X", "Zen 4", 12, 24, true, false, 2),
        new CpuCatalogEntry("AMD", "AMD Ryzen 9 7950X3D", "Zen 4 / 3D V-Cache", 16, 32, true, false, 2),
        new CpuCatalogEntry("AMD", "AMD Ryzen 7 9700X", "Zen 5", 8, 16, true, false, 1),
        new CpuCatalogEntry("Intel", "Intel Core i7-10700K", "Comet Lake", 8, 16, true, false, 1),
        new CpuCatalogEntry("Intel", "Intel Core i7-12700K", "Alder Lake", 12, 20, true, true, 1),
        new CpuCatalogEntry("Intel", "Intel Core i5-13600K", "Raptor Lake", 14, 20, true, true, 1),
        new CpuCatalogEntry("Intel", "Intel Core i7-13700K", "Raptor Lake", 16, 24, true, true, 1),
        new CpuCatalogEntry("Intel", "Intel Core i9-14900K", "Raptor Lake Refresh", 24, 32, true, true, 1),
    ];
}
