using System;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Domain;

namespace ApexStackPlan.Wpf.Application
{
    internal interface IProductionWriteRepository
    {
        Task SaveAsync(QueueProductionRow original, QueueProductionRow desired, DatabaseEditBatch additionalEdits, CancellationToken cancellationToken);
    }

    internal interface IProfileEditRepository
    {
        Task SaveAsync(DatabaseEditBatch batch, CancellationToken cancellationToken);
    }

    internal interface IBackgroundProductionProcessor
    {
        Task<BackgroundProductionResult> ProcessAsync(int press, CancellationToken cancellationToken);
    }

    /// <summary>Coordinates production edits without depending on WPF controls or SQL providers.</summary>
    internal sealed class ProductionController
    {
        private readonly IProductionWriteRepository _repository;
        private readonly OperatorRole _roles;
        private readonly IProductionEditValidator _validator;

        internal ProductionController(IProductionWriteRepository repository, OperatorRole roles, IProductionEditValidator validator = null)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _roles = roles;
            _validator = validator ?? ProductionEditValidator.Default;
        }

        internal void Validate(QueueProductionRow original, QueueProductionRow desired)
        {
            _validator.Validate(original, desired, _roles);
        }

        internal async Task SaveAsync(QueueProductionRow original, QueueProductionRow desired, DatabaseEditBatch additionalEdits, CancellationToken cancellationToken)
        {
            if (original == null)
            {
                throw new ArgumentNullException(nameof(original));
            }

            if (desired == null)
            {
                throw new ArgumentNullException(nameof(desired));
            }

            cancellationToken.ThrowIfCancellationRequested();
            _validator.Validate(original, desired, _roles);
            if (additionalEdits?.Any == true)
            {
                OperatorSession.Require(_roles, OperatorRole.Office);
            }
            // The data adapter revalidates identity/roles inside every retry transaction.
            await _repository.SaveAsync(original.Copy(), desired.Copy(), additionalEdits?.Copy(), cancellationToken).ConfigureAwait(false);
        }
    }

    internal sealed class ProfileEditController
    {
        private readonly IProfileEditRepository _repository;

        internal ProfileEditController(IProfileEditRepository repository)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        internal Task SaveAsync(DatabaseEditBatch batch, CancellationToken cancellationToken)
        {
            if (batch == null)
            {
                throw new ArgumentNullException(nameof(batch));
            }

            cancellationToken.ThrowIfCancellationRequested();
            return _repository.SaveAsync(batch.Copy(), cancellationToken);
        }
    }
}
