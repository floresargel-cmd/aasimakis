using System;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf.Infrastructure.Data
{
    /// <summary>Revalidates equipment permissions before any external command is attempted.</summary>
    internal sealed class EquipmentAuthorizationService
    {
        private readonly ISqlUnitOfWork _unitOfWork;

        internal EquipmentAuthorizationService(ISqlUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        }

        internal async Task AuthorizeAsync(ProductionConnectionSettings settings, OperatorSession user, CancellationToken cancellationToken)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }
            if (user == null)
            {
                throw new UnauthorizedAccessException("Sign in with Stacker permission before sending equipment commands.");
            }

            await _unitOfWork.ExecuteAsync(settings.ConnectionString, async (connection, transaction, token) =>
            {
                OperatorSession.Require(await user.RevalidateAsync(connection, transaction, token).ConfigureAwait(false), OperatorRole.Stacker);
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
