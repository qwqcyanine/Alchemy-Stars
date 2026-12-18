using AlchemyStars.Engine;

namespace AlchemyStars.Cw25Regression;

internal static class AdditionalChecks
{
    public static void RunAll(
        Action<string, Action> run,
        Action<bool, string> check,
        Action<string, string> parseLua,
        Cod20Stats stats)
    {
        run("fixture stats: all 9 golden weapons resolve", () =>
        {
            foreach (var spec in Fixtures.GoldenSpecs)
            {
                var found = stats.Find(spec.StatsToken);
                check(found is not null, $"Stats token {spec.StatsToken} did not resolve in fixture JSON");
            }
        });
    }
}
