using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ServerManager.Application.Authorization;
using ServerManager.Infrastructure.Identity;
using ServerManager.Infrastructure.Persistence;
using ServerManager.Web.Framework.Mvc;
using ServerManager.Web.RateLimiting;

namespace ServerManager.Web.Controllers;

public sealed class DesktopSetupModel
{
    [Required(ErrorMessage = "E-posta adresinizi girin.")]
    [EmailAddress(ErrorMessage = "Geçerli bir e-posta adresi girin.")]
    [MaxLength(256, ErrorMessage = "E-posta en fazla 256 karakter olabilir.")]
    public string Email { get; set; } = "";

    [Required(ErrorMessage = "Parolanızı girin.")]
    [MaxLength(256, ErrorMessage = "Parola en fazla 256 karakter olabilir.")]
    public string Password { get; set; } = "";

    [Compare(nameof(Password), ErrorMessage = "Parolalar eşleşmiyor.")]
    public string ConfirmPassword { get; set; } = "";
}

[AllowAnonymous]
public sealed class DesktopSetupController(ApplicationDbContext db, UserManager<ApplicationUser> users) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        if (!db.Database.IsSqlite())
            return NotFound();

        if (await db.Users.AnyAsync())
            return RedirectToAction("Index", "Dashboard");

        return View(new DesktopSetupModel());
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    public async Task<IActionResult> Index(DesktopSetupModel model)
    {
        if (!db.Database.IsSqlite())
            return NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Users.AnyAsync())
            return NotFound();

        if (!ModelState.IsValid)
            return this.ApiInvalidModel();

        var admin = new ApplicationUser
        {
            Email = model.Email,
            UserName = model.Email,
            EmailConfirmed = true,
            FullName = "Yönetici"
        };
        var result = await users.CreateAsync(admin, model.Password);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(error.Code.StartsWith("Password", StringComparison.Ordinal)
                    ? nameof(model.Password) : nameof(model.Email), error.Description);
            return this.ApiInvalidModel();
        }

        if (!(await users.AddToRoleAsync(admin, Roles.SuperAdmin)).Succeeded)
            throw new InvalidOperationException("Yönetici rolü atanamadı.");
        await transaction.CommitAsync();
        return this.ApiSuccess("Hesabınız oluşturuldu.", Url.Action("Login", "Account"));
    }
}
