using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using VendingAdSystem.Application.DTOs;
using VendingAdSystem.Domain.Entities;
using VendingAdSystem.Infrastructure.Repositories.Interfaces;

namespace VendingAdSystem.Application.Services;

public interface IAuthService
{
    Task<AuthResponse> RegisterUserAsync(RegisterRequest request);
    Task<AuthResponse> LoginUserAsync(LoginRequest request);
    Task<AuthResponse> LoginAdminAsync(LoginRequest request);
}

public class AuthService : IAuthService
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Admin> _admins;
    private readonly IPasswordHashingService _passwordHashingService;

    public AuthService(
        IRepository<User> users,
        IRepository<Admin> admins,
        IPasswordHashingService passwordHashingService)
    {
        _users = users;
        _admins = admins;
        _passwordHashingService = passwordHashingService;
    }

    public async Task<AuthResponse> RegisterUserAsync(RegisterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return new AuthResponse { Success = false, Message = "Enter your email or username and your password." };

        if (request.Password != request.ConfirmPassword)
            return new AuthResponse { Success = false, Message = "Passwords do not match." };

        if (request.Password.Length < 6)
            return new AuthResponse { Success = false, Message = "Password must be at least 6 characters." };

        var username = request.Username.Trim();
        var existingUser = await _users.Query().FirstOrDefaultAsync(u => u.Username == username);
        if (existingUser != null)
            return new AuthResponse { Success = false, Message = "Username already exists." };

        var user = new User
        {
            Username = username,
            Email = request.Email,
            PasswordHash = _passwordHashingService.HashPassword(request.Password),
            FullName = request.FullName,
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };

        await _users.AddAsync(user);
        await _users.SaveChangesAsync();

        return new AuthResponse
        {
            Success = true,
            Message = "Account created.",
            User = ToUserInfo(user)
        };
    }

    public async Task<AuthResponse> LoginUserAsync(LoginRequest request)
    {
        var login = GetLoginValue(request);
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(request.Password))
            return new AuthResponse { Success = false, Message = "Enter your email or username and your password." };

        var user = await _users.Query().FirstOrDefaultAsync(u => u.Username == login || u.Email == login);
        if (user == null)
            return new AuthResponse { Success = false, Message = "Invalid email or password." };

        var verification = _passwordHashingService.VerifyPassword(user.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed || !user.IsActive)
            return new AuthResponse { Success = false, Message = "Invalid email or password." };

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _passwordHashingService.HashPassword(request.Password);
            await _users.SaveChangesAsync();
        }

        return new AuthResponse
        {
            Success = true,
            Message = "Login successful.",
            Token = GenerateToken(user.Id.ToString(), user.Email, "User"),
            User = ToUserInfo(user)
        };
    }

    public async Task<AuthResponse> LoginAdminAsync(LoginRequest request)
    {
        var login = GetLoginValue(request);
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(request.Password))
            return new AuthResponse { Success = false, Message = "Enter your email or username and your password." };

        var admin = await _admins.Query().FirstOrDefaultAsync(a => a.Email == login);
        if (admin == null)
            return new AuthResponse { Success = false, Message = "Invalid email or password." };

        var verification = _passwordHashingService.VerifyPassword(admin.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed || !admin.IsActive)
            return new AuthResponse { Success = false, Message = "Invalid email or password." };

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            admin.PasswordHash = _passwordHashingService.HashPassword(request.Password);
            await _admins.SaveChangesAsync();
        }

        return new AuthResponse
        {
            Success = true,
            Message = "Login successful.",
            Token = GenerateToken(admin.Id.ToString(), admin.Email, admin.Role),
            User = new UserInfo
            {
                Id = admin.Id,
                Username = admin.Email,
                Email = admin.Email,
                FullName = admin.FullName,
                Role = admin.Role
            }
        };
    }

    private static UserInfo ToUserInfo(User user)
    {
        return new UserInfo
        {
            Id = user.Id,
            Username = user.Username,
            Email = user.Email,
            FullName = user.FullName,
            Role = "User"
        };
    }

    private static string GetLoginValue(LoginRequest request)
    {
        return !string.IsNullOrWhiteSpace(request.Username)
            ? request.Username.Trim()
            : request.Email.Trim();
    }

    private static AuthToken GenerateToken(string userId, string email, string role)
    {
        var expiresAt = DateTime.UtcNow.AddHours(24);
        var accessToken = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userId}|{email}|{role}|{expiresAt.Ticks}"));

        return new AuthToken
        {
            AccessToken = accessToken,
            RefreshToken = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userId}|{Guid.NewGuid()}")),
            ExpiresAt = expiresAt
        };
    }
}
