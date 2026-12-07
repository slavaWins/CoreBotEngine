using CoreBotEngine.Configs;
using CoreBotEngine.Payments;

namespace CoreBotEngine.Tests
{
    public class TariffCatalogTests
    {
        private static TariffCatalog Catalog(params TariffConfig[] tariffs) => new(new BotEngineSettings { Tariffs = tariffs.ToList() });

        [Fact]
        public void All_SortedByOrderThenPrice_WithoutFreeAndEmpty()
        {
            var catalog = Catalog(
                new TariffConfig { Key = "c", Order = 2, Price = 1 },
                new TariffConfig { Key = "b", Order = 1, Price = 200 },
                new TariffConfig { Key = "a", Order = 1, Price = 100 },
                new TariffConfig { Key = "free" },
                new TariffConfig { Key = " " });

            Assert.Equal(new[] { "a", "b", "c" }, catalog.All.Select(x => x.Key).ToArray());
        }

        [Fact]
        public void Plan_FilledByOrder_AndNotAbovePlan3()
        {
            var catalog = Catalog(
                new TariffConfig { Key = "a", Order = 1 },
                new TariffConfig { Key = "b", Order = 2 },
                new TariffConfig { Key = "c", Order = 3 },
                new TariffConfig { Key = "d", Order = 4 },
                new TariffConfig { Key = "e", Order = 5, Plan = (ESubscriptionPlan)9 },
                new TariffConfig { Key = "f", Order = 6, Plan = ESubscriptionPlan.Plan1 });

            Assert.Equal(
                new[]
                {
                    ESubscriptionPlan.Plan1, ESubscriptionPlan.Plan2, ESubscriptionPlan.Plan3,
                    ESubscriptionPlan.Plan3, ESubscriptionPlan.Plan3, ESubscriptionPlan.Plan1,
                },
                catalog.All.Select(x => x.Plan).ToArray());
        }

        [Fact]
        public void PlanOf_RemovedTariff_KeepsAccess()
        {
            var catalog = Catalog(new TariffConfig { Key = "vip", Plan = ESubscriptionPlan.Plan2 });

            Assert.Equal(ESubscriptionPlan.Plan2, catalog.PlanOf("VIP"));
            Assert.Equal(ESubscriptionPlan.None, catalog.PlanOf(null));
            Assert.Equal(ESubscriptionPlan.None, catalog.PlanOf("free"));
            Assert.Equal(ESubscriptionPlan.Plan1, catalog.PlanOf("removed"));
        }

        [Fact]
        public void Titles()
        {
            var catalog = Catalog(new TariffConfig { Key = "vip", Title = "VIP", Plan = ESubscriptionPlan.Plan2 });

            Assert.Equal("VIP", catalog.Title("vip"));
            Assert.Equal(TariffCatalog.FreeTitle, catalog.Title("free"));
            Assert.Equal("removed", catalog.Title("removed"));

            Assert.Equal("VIP", catalog.Title(ESubscriptionPlan.Plan2));
            Assert.Equal(TariffCatalog.FreeTitle, catalog.Title(ESubscriptionPlan.None));
            Assert.Equal("Plan3", catalog.Title(ESubscriptionPlan.Plan3));
        }
    }
}
