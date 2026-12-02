namespace ApexStackPlan.Wpf
{
    internal static class LegacyProductionProjection
    {
        internal const string QuantitySql = @"CASE WHEN ISNULL(ep.billetsNo,0)>0 AND ISNULL(ep.billetLength,0)>0 THEN
 CONVERT(int,CASE WHEN ISNULL(ep.runOutLength,0)*0.001*ISNULL(ep.dieMultiplicity,0)*ISNULL(ep.linearDencity,0)>0
 THEN CONVERT(float,ep.billetsNo)*(CONVERT(float,ep.billetLength)-ISNULL(CONVERT(float,ep.billetButtLength),0))*0.0871 /
 NULLIF(CONVERT(float,ep.runOutLength)*0.001*CONVERT(float,ep.dieMultiplicity)*CONVERT(float,ep.linearDencity),0) ELSE 0 END)
 * CONVERT(int,CASE WHEN ISNULL(ep.length,0)>0 THEN ISNULL(CONVERT(float,ep.dieMultiplicity),0)*(ISNULL(CONVERT(float,ep.runOutLength),0)-ISNULL(CONVERT(float,ep.scrapFrontLength),0)-ISNULL(CONVERT(float,ep.scrapRearLength),0))/ep.length ELSE 0 END)
 ELSE COALESCE(src.RunPc,ep.totalQuantity) END";
    }
}
