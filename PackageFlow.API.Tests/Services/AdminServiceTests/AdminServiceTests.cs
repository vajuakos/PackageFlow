using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PackageFlow.API.Data;
using PackageFlow.API.Models;
using PackageFlow.API.Services.Admin;
using PackageFlow.Shared.Constants;
using PackageFlow.Shared.DTOs.Admin;
using PackageFlow.Shared.Enums;

namespace PackageFlow.API.Tests.Services.AdminServiceTests
{
    public class AdminServiceTests : ServiceTestBase
    {
        private const int CourierId = 10;
        private const int OtherCourierId = 11;
        private const int CustomerId = 20;

        private readonly UserManager<AppUser> _userManager;
        private readonly AdminService _adminService;

        public AdminServiceTests()
        {
            // Real UserManager on the in-memory test database
            _userManager = CreateUserManager(_context);
            _adminService = new AdminService(_context, _userManager, NullLogger<AdminService>.Instance);

            SeedRolesAndUsers();
        }

        [Fact]
        public async Task UpdatePackageAsync_ToDeliveryAssignedWithoutCourier_ReturnsFalse()
        {
            // Arrange
            var package = CreatePackage("ADM-001", PackageStatus.InWarehouse);
            _context.Packages.Add(package);
            await _context.SaveChangesAsync();

            var request = CreateUpdateRequest(package, PackageStatus.DeliveryAssigned);

            // Act
            var result = await _adminService.UpdatePackageAsync("ADM-001", request, _userId);

            // Assert
            Assert.False(result);
            var saved = await _context.Packages.AsNoTracking().SingleAsync(p => p.TrackingNumber == "ADM-001");
            Assert.Equal(PackageStatus.InWarehouse, saved.Status);
        }

        [Fact]
        public async Task UpdatePackageAsync_ToDelivered_FillsMissingTimestampsAndAddsHistory()
        {
            // Arrange
            var package = CreatePackage("ADM-002", PackageStatus.DeliveryAssigned);
            package.DeliveryCourierId = CourierId;
            _context.Packages.Add(package);
            await _context.SaveChangesAsync();

            var request = CreateUpdateRequest(package, PackageStatus.Delivered);

            // Act
            var result = await _adminService.UpdatePackageAsync("ADM-002", request, _userId);

            // Assert
            Assert.True(result);

            var saved = await _context.Packages.AsNoTracking().SingleAsync(p => p.TrackingNumber == "ADM-002");
            Assert.Equal(PackageStatus.Delivered, saved.Status);
            Assert.NotNull(saved.OutForDeliveryAt);
            Assert.NotNull(saved.DeliveredAt);

            var history = await _context.PackageStatusHistories.AsNoTracking()
                .SingleAsync(h => h.PackageId == saved.Id);
            Assert.Equal(PackageStatus.Delivered, history.Status);
            Assert.Equal(_userId, history.ChangedByUserId);
        }

        [Fact]
        public async Task DeletePackageAsync_ExistingPackage_RemovesPackageAndHistory()
        {
            // Arrange
            var package = CreatePackage("ADM-003", PackageStatus.Registered);
            package.StatusHistory.Add(new PackageStatusHistory
            {
                Status = PackageStatus.Registered,
                Timestamp = DateTime.UtcNow,
                Note = "Created"
            });
            _context.Packages.Add(package);
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.DeletePackageAsync("ADM-003");

            // Assert
            Assert.True(result);
            Assert.False(await _context.Packages.AnyAsync(p => p.TrackingNumber == "ADM-003"));
            Assert.Equal(0, await _context.PackageStatusHistories.CountAsync());
        }

        [Fact]
        public async Task AssignPickupCourierAsync_WhenRegistered_AssignsCourierAndSetsPickupAssigned()
        {
            // Arrange
            _context.Packages.Add(CreatePackage("ADM-004", PackageStatus.Registered));
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.AssignPickupCourierAsync("ADM-004", CourierId, _userId);

            // Assert
            Assert.True(result);
            var saved = await _context.Packages.AsNoTracking().SingleAsync(p => p.TrackingNumber == "ADM-004");
            Assert.Equal(PackageStatus.PickupAssigned, saved.Status);
            Assert.Equal(CourierId, saved.PickupCourierId);
        }

        [Fact]
        public async Task AssignDeliveryCourierAsync_WhenOutForDelivery_ChangesCourier()
        {
            // Arrange
            var package = CreatePackage("ADM-005", PackageStatus.OutForDelivery);
            package.DeliveryCourierId = CourierId;
            _context.Packages.Add(package);
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.AssignDeliveryCourierAsync("ADM-005", OtherCourierId, _userId);

            // Assert
            Assert.True(result);
            var saved = await _context.Packages.AsNoTracking().SingleAsync(p => p.TrackingNumber == "ADM-005");
            Assert.Equal(OtherCourierId, saved.DeliveryCourierId);
            Assert.Equal(PackageStatus.OutForDelivery, saved.Status);
        }

        [Fact]
        public async Task AssignPickupCourierAsync_WhenDelivered_ReturnsFalse()
        {
            // Arrange
            _context.Packages.Add(CreatePackage("ADM-006", PackageStatus.Delivered));
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.AssignPickupCourierAsync("ADM-006", CourierId, _userId);

            // Assert
            Assert.False(result);
        }

        [Fact]
        public async Task AssignPickupCourierAsync_ToNonCourierUser_ReturnsFalse()
        {
            // Arrange
            _context.Packages.Add(CreatePackage("ADM-007", PackageStatus.Registered));
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.AssignPickupCourierAsync("ADM-007", CustomerId, _userId);

            // Assert
            Assert.False(result);
        }

        [Fact]
        public async Task DeleteUserAsync_DeletingOwnAccount_ReturnsFalse()
        {
            // Act
            var result = await _adminService.DeleteUserAsync(_userId, _userId);

            // Assert
            Assert.False(result);
            Assert.True(await _context.Users.AnyAsync(u => u.Id == _userId));
        }

        [Fact]
        public async Task DeleteUserAsync_CourierWithActivePackage_ReturnsFalse()
        {
            // Arrange
            var package = CreatePackage("ADM-008", PackageStatus.PickupAssigned);
            package.PickupCourierId = CourierId;
            _context.Packages.Add(package);
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.DeleteUserAsync(CourierId, _userId);

            // Assert
            Assert.False(result);
            Assert.True(await _context.Users.AnyAsync(u => u.Id == CourierId));
        }

        [Fact]
        public async Task DeleteUserAsync_UserWithPackages_KeepsPackagesAndClearsReference()
        {
            // Arrange
            var package = CreatePackage("ADM-009", PackageStatus.Delivered);
            package.SenderUserId = CustomerId;
            _context.Packages.Add(package);
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.DeleteUserAsync(CustomerId, _userId);

            // Assert
            Assert.True(result);
            Assert.False(await _context.Users.AnyAsync(u => u.Id == CustomerId));

            var saved = await _context.Packages.AsNoTracking().SingleAsync(p => p.TrackingNumber == "ADM-009");
            Assert.Null(saved.SenderUserId);
            Assert.Equal("Teszt Feladó", saved.SenderName);
        }

        [Fact]
        public async Task CreateStaffUserAsync_WithCourierRole_CreatesUserWithRoleAndProfile()
        {
            // Arrange
            var request = new CreateStaffUserRequest
            {
                FullName = "Új Futár",
                Email = "uj.futar@teszt.hu",
                PhoneNumber = "+36301112222",
                Password = "Teszt123!",
                Role = UserRoles.Courier,
                VehiclePlateNumber = "ABC-123"
            };

            // Act
            var result = await _adminService.CreateStaffUserAsync(request);

            // Assert
            Assert.True(result);

            var user = await _userManager.FindByEmailAsync("uj.futar@teszt.hu");
            Assert.NotNull(user);
            Assert.True(await _userManager.IsInRoleAsync(user, UserRoles.Courier));

            var profile = await _context.CourierProfiles.SingleOrDefaultAsync(cp => cp.UserId == user.Id);
            Assert.NotNull(profile);
            Assert.Equal("ABC-123", profile.VehiclePlateNumber);
        }

        [Fact]
        public async Task CreateStaffUserAsync_CourierWithoutPlateNumber_ReturnsFalse()
        {
            // Arrange
            var request = new CreateStaffUserRequest
            {
                FullName = "Rendszám Nélkül",
                Email = "nincs.rendszam@teszt.hu",
                Password = "Teszt123!",
                Role = UserRoles.Courier
            };

            // Act
            var result = await _adminService.CreateStaffUserAsync(request);

            // Assert
            Assert.False(result);
            Assert.Null(await _userManager.FindByEmailAsync("nincs.rendszam@teszt.hu"));
        }

        [Fact]
        public async Task CreateStaffUserAsync_WithCustomerRole_ReturnsFalse()
        {
            // Arrange
            var request = new CreateStaffUserRequest
            {
                FullName = "Új Ügyfél",
                Email = "uj.ugyfel@teszt.hu",
                Password = "Teszt123!",
                Role = UserRoles.Customer
            };

            // Act
            var result = await _adminService.CreateStaffUserAsync(request);

            // Assert
            Assert.False(result);
            Assert.Null(await _userManager.FindByEmailAsync("uj.ugyfel@teszt.hu"));
        }

        [Fact]
        public async Task UpdateUserAsync_EmailUsedByOtherUser_ReturnsFalse()
        {
            // Arrange
            var request = new UpdateUserRequest
            {
                FullName = "Kovács Béla",
                Email = "ugyfel@teszt.hu"
            };

            // Act
            var result = await _adminService.UpdateUserAsync(CourierId, request);

            // Assert
            Assert.False(result);
        }

        [Fact]
        public async Task UpdateUserAsync_Courier_UpdatesNameAndPlateNumber()
        {
            // Arrange
            var request = new UpdateUserRequest
            {
                FullName = "Kovács Béla János",
                Email = "futar@teszt.hu",
                PhoneNumber = "+36309998888",
                VehiclePlateNumber = "XYZ-999"
            };

            // Act
            var result = await _adminService.UpdateUserAsync(CourierId, request);

            // Assert
            Assert.True(result);

            var user = await _context.Users.AsNoTracking().SingleAsync(u => u.Id == CourierId);
            Assert.Equal("Kovács Béla János", user.FullName);

            var profile = await _context.CourierProfiles.AsNoTracking().SingleAsync(cp => cp.UserId == CourierId);
            Assert.Equal("XYZ-999", profile.VehiclePlateNumber);
        }

        [Fact]
        public async Task GetStatisticsAsync_CalculatesWarehouseUtilizationAndDeliveryTimes()
        {
            // Arrange
            var warehouse = new Warehouse
            {
                Name = "Teszt raktár",
                MaxCapacity = 10,
                Address = CreateAddress()
            };
            _context.Warehouses.Add(warehouse);
            await _context.SaveChangesAsync();

            var day1 = new DateTime(2026, 11, 1);
            var day2 = new DateTime(2026, 11, 2);

            // Still in the warehouse since day 1
            var stored = CreatePackage("ADM-010", PackageStatus.InWarehouse);
            stored.WarehouseId = warehouse.Id;
            stored.CreatedAt = day1.AddHours(-12);
            stored.ReceivedInWarehouseAt = day1.AddHours(10);

            // Left the warehouse on day 2 and was delivered 4 hours later
            var delivered = CreatePackage("ADM-011", PackageStatus.Delivered);
            delivered.WarehouseId = warehouse.Id;
            delivered.PickupCourierId = CourierId;
            delivered.DeliveryCourierId = CourierId;
            delivered.CreatedAt = day1.AddHours(-12);
            delivered.PickedUpAt = day1.AddHours(8);
            delivered.ReceivedInWarehouseAt = day1.AddHours(9);
            delivered.OutForDeliveryAt = day2.AddHours(8);
            delivered.DeliveredAt = day2.AddHours(12);

            _context.Packages.AddRange(stored, delivered);
            await _context.SaveChangesAsync();

            // Act
            var result = await _adminService.GetStatisticsAsync(day1, new DateTime(2026, 11, 3));

            // Assert
            Assert.Equal(2, result.TotalPackageCount);
            Assert.Equal(1, result.ActivePackageCount);
            Assert.Equal(1, result.DeliveredInPeriodCount);
            Assert.Equal(4.0, result.AverageDeliveryTimeHours);
            Assert.Equal(28.0, result.AverageTotalTransitTimeHours);

            var warehouseStats = Assert.Single(result.Warehouses);
            Assert.Equal(1, warehouseStats.CurrentPackageCount);
            Assert.Equal(10.0, warehouseStats.CurrentUtilizationPercent);
            Assert.Equal(2, warehouseStats.PeakPackageCount);
            Assert.Equal(new[] { 2, 1, 1 }, warehouseStats.History.Select(h => h.PackageCount));

            var courierStats = result.Couriers.Single(c => c.CourierUserId == CourierId);
            Assert.Equal(1, courierStats.PickupCount);
            Assert.Equal(1, courierStats.DeliveredCount);
            Assert.Equal(4.0, courierStats.AverageDeliveryTimeHours);
        }

        [Fact]
        public async Task GetStatisticsAsync_StartDateAfterEndDate_ThrowsException()
        {
            // Act & Assert
            await Assert.ThrowsAsync<ArgumentException>(() =>
                _adminService.GetStatisticsAsync(new DateTime(2026, 11, 5), new DateTime(2026, 11, 1)));
        }

        private void SeedRolesAndUsers()
        {
            _context.Roles.AddRange(
                new IdentityRole<int> { Id = 1, Name = UserRoles.Customer, NormalizedName = UserRoles.Customer.ToUpperInvariant() },
                new IdentityRole<int> { Id = 2, Name = UserRoles.Courier, NormalizedName = UserRoles.Courier.ToUpperInvariant() },
                new IdentityRole<int> { Id = 3, Name = UserRoles.WarehouseManager, NormalizedName = UserRoles.WarehouseManager.ToUpperInvariant() },
                new IdentityRole<int> { Id = 4, Name = UserRoles.Admin, NormalizedName = UserRoles.Admin.ToUpperInvariant() });

            AddUser(_userId, "Teszt Admin", "admin@teszt.hu", roleId: 4);
            AddUser(CourierId, "Kovács Béla", "futar@teszt.hu", roleId: 2, plateNumber: "AAA-111");
            AddUser(OtherCourierId, "Szabó Péter", "futar2@teszt.hu", roleId: 2, plateNumber: "BBB-222");
            AddUser(CustomerId, "Teszt Elek", "ugyfel@teszt.hu", roleId: 1);

            _context.SaveChanges();
        }

        private void AddUser(int id, string fullName, string email, int roleId, string? plateNumber = null)
        {
            _context.Users.Add(new AppUser
            {
                Id = id,
                FullName = fullName,
                UserName = email,
                NormalizedUserName = email.ToUpperInvariant(),
                Email = email,
                NormalizedEmail = email.ToUpperInvariant(),
                SecurityStamp = Guid.NewGuid().ToString()
            });

            _context.UserRoles.Add(new IdentityUserRole<int> { UserId = id, RoleId = roleId });

            if (plateNumber != null)
                _context.CourierProfiles.Add(new CourierProfile { UserId = id, VehiclePlateNumber = plateNumber });
        }

        private static UserManager<AppUser> CreateUserManager(AppDbContext context)
        {
            var store = new UserStore<AppUser, IdentityRole<int>, AppDbContext, int>(context);

            return new UserManager<AppUser>(
                store,
                Options.Create(new IdentityOptions()),
                new PasswordHasher<AppUser>(),
                new IUserValidator<AppUser>[] { new UserValidator<AppUser>() },
                new IPasswordValidator<AppUser>[] { new PasswordValidator<AppUser>() },
                new UpperInvariantLookupNormalizer(),
                new IdentityErrorDescriber(),
                null!,
                NullLogger<UserManager<AppUser>>.Instance);
        }

        private static Package CreatePackage(string trackingNumber, PackageStatus status)
        {
            return new Package
            {
                TrackingNumber = trackingNumber,
                Status = status,
                Size = PackageSize.Small,
                WeightKg = 1.5m,
                ScheduledPickupDate = new DateOnly(2026, 11, 1),
                CreatedAt = DateTime.UtcNow,

                SenderName = "Teszt Feladó",
                SenderEmail = "felado@teszt.hu",
                SenderPhone = "+36301234567",
                SenderAddress = CreateAddress(),

                RecipientName = "Teszt Címzett",
                RecipientEmail = "cimzett@teszt.hu",
                RecipientPhone = "+36209876543",
                DeliveryAddress = CreateAddress()
            };
        }

        private static Address CreateAddress()
        {
            return new Address
            {
                Country = "Magyarország",
                State = "Veszprém",
                PostalCode = "8200",
                City = "Veszprém",
                Street = "Egyetem utca",
                StreetNumber = "10"
            };
        }

        private static AdminUpdatePackageRequest CreateUpdateRequest(Package package, PackageStatus newStatus)
        {
            return new AdminUpdatePackageRequest
            {
                Status = newStatus,
                Size = package.Size,
                WeightKg = package.WeightKg,
                ScheduledPickupDate = package.ScheduledPickupDate.ToDateTime(TimeOnly.MinValue),

                RecipientName = package.RecipientName,
                RecipientEmail = package.RecipientEmail,
                RecipientPhone = package.RecipientPhone,

                DeliveryCountry = package.DeliveryAddress.Country,
                DeliveryState = package.DeliveryAddress.State,
                DeliveryPostalCode = package.DeliveryAddress.PostalCode,
                DeliveryCity = package.DeliveryAddress.City,
                DeliveryStreet = package.DeliveryAddress.Street,
                DeliveryStreetNumber = package.DeliveryAddress.StreetNumber
            };
        }
    }
}
