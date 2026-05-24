using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DemoApp.Repositories;

public class UserRepository : IUserRepository
{
    private readonly AppDbContext _db;

    public UserRepository(AppDbContext db)
    {
        _db = db;
    }

    public async Task<User?> GetByIdAsync(Guid id)
    {
        return await _db.Users.FindAsync(id);
    }

    public async Task<User?> GetByEmailAsync(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("Email must not be empty.", nameof(email));

        return await _db.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == email.ToLower());
    }

    public async Task<User> CreateAsync(CreateUserRequest request)
    {
        if (await EmailExistsAsync(request.Email))
            throw new DuplicateEmailException(request.Email);

        var user = new User
        {
            Id           = Guid.NewGuid(),
            Email        = request.Email.ToLower().Trim(),
            DisplayName  = request.DisplayName,
            PasswordHash = BCrypt.HashPassword(request.Password),
            Role         = UserRole.Customer,
            CreatedAt    = DateTime.UtcNow,
            IsActive     = true
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user;
    }

    public async Task<bool> UpdatePasswordAsync(Guid userId, string currentPassword, string newPassword)
    {
        var user = await _db.Users.FindAsync(userId)
            ?? throw new UserNotFoundException(userId);

        if (!BCrypt.Verify(currentPassword, user.PasswordHash))
            return false;

        user.PasswordHash    = BCrypt.HashPassword(newPassword);
        user.PasswordChangedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task DeactivateAsync(Guid userId)
    {
        var user = await _db.Users.FindAsync(userId)
            ?? throw new UserNotFoundException(userId);

        user.IsActive       = false;
        user.DeactivatedAt  = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<User>> SearchAsync(string query, int pageSize = 50)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        var normalised = query.ToLower().Trim();
        return await _db.Users
            .Where(u => u.IsActive &&
                        (u.Email.Contains(normalised) || u.DisplayName.ToLower().Contains(normalised)))
            .OrderBy(u => u.DisplayName)
            .Take(pageSize)
            .ToListAsync();
    }

    private async Task<bool> EmailExistsAsync(string email)
    {
        return await _db.Users.AnyAsync(u => u.Email == email.ToLower().Trim());
    }
}
