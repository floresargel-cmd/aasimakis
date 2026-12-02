using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class LegacyProductionSynchronizer
    {
        private readonly string erpTable;
        internal LegacyProductionSynchronizer(string erpTable = "Epics.foy.SOItemDept")
        {
            if (erpTable != "Epics.foy.SOItemDept" && erpTable != "dbo.ParityErpQuantities")
            {
                throw new InvalidDataException("Unsupported production quantity source.");
            }

            this.erpTable = erpTable;
        }
        internal async Task<int> SynchronizeAsync(SqlConnection connection, SqlTransaction transaction, int press, CancellationToken token)
        {
            // No writes occur in LiveProductionRepository. Only the signed-in worker
            // calls this under its existing ownership lock and transaction.
            using (var schema = new SqlCommand("SELECT CASE WHEN OBJECT_ID(@erp) IS NOT NULL AND OBJECT_ID('dbo.LayerSummary') IS NOT NULL AND COL_LENGTH('dbo.epicsProduction2','billetsNo') IS NOT NULL THEN 1 ELSE 0 END", connection, transaction))
            {
                schema.Parameters.Add("@erp", SqlDbType.NVarChar, 128).Value = erpTable;
                if (Convert.ToInt32(await schema.ExecuteScalarAsync(token)) != 1)
                {
                    throw new InvalidDataException("Production counter sources or billet columns are unavailable. Check database access and schema.");
                }
            }
            int changed = 0;
            using (var command = new SqlCommand(@"UPDATE ep SET totalQuantity=" + LegacyProductionProjection.QuantitySql + @",quantityInBaskets=ISNULL(history.totalPcs,0)
FROM dbo.epicsProduction2 ep
OUTER APPLY (SELECT TOP(1) RunPc FROM " + erpTable + @" sid WHERE sid.SONum=TRY_CONVERT(int,PARSENAME(REPLACE(LTRIM(RTRIM(ep.soNum)),'-','.'),3))
 AND sid.SOItemNum=TRY_CONVERT(int,PARSENAME(REPLACE(LTRIM(RTRIM(ep.soNum)),'-','.'),2)) AND sid.deptNum='ORDER') src
OUTER APPLY (SELECT SUM(CONVERT(bigint,total_pcs)) totalPcs FROM dbo.LayerSummary WHERE sonum=ep.soNum) history
WHERE ep.pressNum=@press AND ep.status=0 AND (ISNULL(ep.totalQuantity,-1)<>ISNULL(" + LegacyProductionProjection.QuantitySql + @",-1)
 OR ISNULL(ep.quantityInBaskets,-1)<>ISNULL(history.totalPcs,0)); SELECT @@ROWCOUNT;", connection, transaction) { CommandTimeout = 15 })
            {
                command.Parameters.Add("@press", SqlDbType.Int).Value = press;
                changed += Convert.ToInt32(await command.ExecuteScalarAsync(token));
            }
            // First queued occurrence supplies imported defaults; existing die rows
            // retain operator edits. Missing ERP rows retain their existing total.
            using (var command = new SqlCommand(@";WITH defaults AS (
 SELECT die,ISNULL(profileSpacing,0) spacing,ISNULL(inComb,0) inComb,ROW_NUMBER() OVER(PARTITION BY die ORDER BY productionOrder,tid) rn
 FROM dbo.epicsProduction2 WHERE pressNum=@press AND status=0 AND quantityInBaskets<totalQuantity AND die>0)
INSERT dbo.profileCode(die,angle,interProfileSpace,multiplicity,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8)
SELECT d.die,0,d.spacing,1,CASE WHEN d.inComb=0 THEN 0 ELSE 1 END,0,0,0,0,0,0,0,0 FROM defaults d
WHERE d.rn=1 AND NOT EXISTS(SELECT 1 FROM dbo.profileCode WITH(UPDLOCK,HOLDLOCK) WHERE die=d.die); SELECT @@ROWCOUNT;", connection, transaction))
            {
                command.Parameters.Add("@press", SqlDbType.Int).Value = press;
                changed += Convert.ToInt32(await command.ExecuteScalarAsync(token));
            }
            return changed;
        }
    }
}
