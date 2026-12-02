using System;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf.Application
{
    internal interface IApplicationServices
    {
        ProductionController CreateProductionController(ProductionConnectionSettings settings, OperatorSession user);
        ProfileEditController CreateProfileEditController(ProductionConnectionSettings settings, OperatorSession user);
        IBackgroundProductionProcessor CreateBackgroundProcessor(ProductionConnectionSettings settings, OperatorSession user);
        Task AuthorizeStackerAsync(ProductionConnectionSettings settings, OperatorSession user, CancellationToken cancellationToken);
    }

    /// <summary>Composition root: binds application contracts to SQL infrastructure adapters.</summary>
    internal sealed class ApplicationServices : IApplicationServices
    {
        internal static readonly IApplicationServices Default = new ApplicationServices();
        private readonly ISqlUnitOfWork _unitOfWork;

        internal ApplicationServices(ISqlUnitOfWork unitOfWork = null)
        {
            _unitOfWork = unitOfWork ?? SqlUnitOfWork.Default;
        }

        public ProductionController CreateProductionController(ProductionConnectionSettings settings, OperatorSession user)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (user == null)
            {
                throw new UnauthorizedAccessException("Sign in before editing production.");
            }

            return new ProductionController(new ProductionQueueStore(settings.ConnectionString, user, settings.TemperConnectionString, _unitOfWork), user.Roles);
        }

        public ProfileEditController CreateProfileEditController(ProductionConnectionSettings settings, OperatorSession user)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            return new ProfileEditController(new ProductionEditStore(settings.ConnectionString, user, _unitOfWork));
        }

        public IBackgroundProductionProcessor CreateBackgroundProcessor(ProductionConnectionSettings settings, OperatorSession user)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            return new BackgroundProductionProcessor(settings.ConnectionString, user, unitOfWork: _unitOfWork);
        }

        public Task AuthorizeStackerAsync(ProductionConnectionSettings settings, OperatorSession user, CancellationToken cancellationToken)
        {
            return new EquipmentAuthorizationService(_unitOfWork).AuthorizeAsync(settings, user, cancellationToken);
        }
    }
}
