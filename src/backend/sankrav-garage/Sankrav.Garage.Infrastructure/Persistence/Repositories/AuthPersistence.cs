using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Sankrav.Garage.Application.Abstractions.Security;
using Sankrav.Garage.Application.Features.Auth.Abstractions;
using Sankrav.Garage.Domain.Entities;
using Sankrav.Garage.Domain.Enums;
using Sankrav.Garage.Domain.Errors;

namespace Sankrav.Garage.Infrastructure.Persistence.Repositories;

internal sealed partial class AuthPersistence(
    Identity.AccountState state,
    Identity.SessionEvidence evidence,
    GarageDbContext dbContext,
    DatabaseLockTimeouts lockTimeouts) : IAuthPersistence
{
    public Task<StaffUser?> FindUserByIdAsync(Guid staffUserId, CancellationToken cancellationToken) =>
        dbContext.StaffUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == staffUserId, cancellationToken);
}
