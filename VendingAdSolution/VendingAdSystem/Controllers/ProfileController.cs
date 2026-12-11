using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using VendingAdSystem.Application.Services;
using VendingAdSystem.Domain.Entities;
using VendingAdSystem.Infrastructure.Repositories.Interfaces;

namespace VendingAdSystem.Controllers;

[Authorize]
[AutoValidateAntiforgeryToken]
public class ProfileController : Controller
{
    private readonly ICurrentSession _currentSession;
    private readonly IRepository<Admin> _admins;
    private readonly IRepository<User> _users;
    private readonly IPasswordHashingService _passwordHashingService;

    public ProfileController(
        ICurrentSession currentSession,
        IRepository<Admin> admins,
        IRepository<User> users,
        IPasswordHashingService passwordHashingService)
    {
        _currentSession = currentSession;
        _admins = admins;
        _users = users;
        _passwordHashingService = passwordHashingService;
    }

    private bool IsLoggedIn()
    {
        return _currentSession.UserId.HasValue || _currentSession.AdminId.HasValue;
    }

    private string? GetUserEmail()
    {
        return _currentSession.UserEmail ?? _currentSession.AdminEmail;
    }

    private string? GetUserRole()
    {
        return _currentSession.AdminId.HasValue ? "Admin" : "User";
    }

    [HttpGet("/account/profile")]
    [HttpGet("/profile")]
    public IActionResult Index()
    {
        if (!IsLoggedIn())
            return RedirectToAction("Login", "Account");

        ViewBag.Email = GetUserEmail();
        ViewBag.Role = GetUserRole();

        return View();
    }

    [HttpPost("/account/profile/change-password")]
    public async Task<IActionResult> ChangePassword([FromForm] string currentPassword, [FromForm] string newPassword, [FromForm] string confirmPassword)
    {
        if (!IsLoggedIn())
            return Unauthorized();

        if (string.IsNullOrWhiteSpace(currentPassword) || string.IsNullOrWhiteSpace(newPassword))
        {
            TempData["Error"] = "Fill in all three password fields.";
            return RedirectToAction("Index");
        }

        if (newPassword != confirmPassword)
        {
            TempData["Error"] = "The new passwords don't match.";
            return RedirectToAction("Index");
        }

        if (newPassword.Length < 6)
        {
            TempData["Error"] = "Use at least 6 characters for the new password.";
            return RedirectToAction("Index");
        }

        var adminId = _currentSession.AdminId;
        var userId = _currentSession.UserId;

        if (adminId != null)
        {
            var admin = await _admins.GetByIdAsync(adminId.Value);
            if (admin == null)
            {
                TempData["Error"] = "Your admin account no longer exists.";
                return RedirectToAction("Index");
            }

            var verification = _passwordHashingService.VerifyPassword(admin.PasswordHash, currentPassword);
            if (verification == PasswordVerificationResult.Failed)
            {
                TempData["Error"] = "Your current password is incorrect.";
                return RedirectToAction("Index");
            }

            admin.PasswordHash = _passwordHashingService.HashPassword(newPassword);
            await _admins.SaveChangesAsync();
            TempData["Success"] = "Password changed.";
        }
        else if (userId != null)
        {
            var user = await _users.GetByIdAsync(userId.Value);
            if (user == null)
            {
                TempData["Error"] = "Your account no longer exists.";
                return RedirectToAction("Index");
            }

            var verification = _passwordHashingService.VerifyPassword(user.PasswordHash, currentPassword);
            if (verification == PasswordVerificationResult.Failed)
            {
                TempData["Error"] = "Your current password is incorrect.";
                return RedirectToAction("Index");
            }

            user.PasswordHash = _passwordHashingService.HashPassword(newPassword);
            await _users.SaveChangesAsync();
            TempData["Success"] = "Password changed.";
        }

        return RedirectToAction("Index");
    }
}
