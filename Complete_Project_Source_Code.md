## Complete Source Code Summary

Generated on 04/11/2026 13:15:25

---

### FaceAttendance.AdminWeb\Controllers\AccountController.cs

```cs

using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace FaceAttendance.AdminWeb.Controllers
{
    public class AccountController : Controller
    {
        private readonly string _connectionString;

        public AccountController(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") 
                ?? "Host=localhost;Port=5432;Database=face_attendance;Username=postgres;Password=postgres";
        }

        [HttpGet]
        public async Task<IActionResult> Login()
        {
            if (User.Identity != null && User.Identity.IsAuthenticated)
            {
                if (User.IsInRole("Student")) return RedirectToAction("MyAttendance", "Student");
                if (User.IsInRole("Faculty")) return RedirectToAction("Dashboard", "Faculty");
                if (User.IsInRole("Admin")) return RedirectToAction("Students", "Admin");
                
                // If they have a legacy cookie without a role, log them out
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Login(string username, string password, string role)
        {
            bool isValid = false;
            string actualRole = role;
            string displayName = username;
            string facultyIdStr = "";
            string studentIdStr = "";

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                
                if (role == "Admin")
                {
                    var query = "SELECT password_hash FROM admins WHERE username = @u";
                    using var cmd = new NpgsqlCommand(query, conn);
                    cmd.Parameters.AddWithValue("u", username);
                    var dbPassword = await cmd.ExecuteScalarAsync() as string;
                    if (dbPassword != null && dbPassword == password) isValid = true;
                }
                else if (role == "Faculty")
                {
                    var query = "SELECT id, name, password_hash FROM faculties WHERE username = @u";
                    using var cmd = new NpgsqlCommand(query, conn);
                    cmd.Parameters.AddWithValue("u", username);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        var dbPassword = reader.GetString(2);
                        if (dbPassword == password)
                        {
                            isValid = true;
                            facultyIdStr = reader.GetInt32(0).ToString();
                            displayName = reader.GetString(1);
                        }
                    }
                }
                else if (role == "Student")
                {
                    // For student, username = Student ID, password = Name (for simple verification)
                    var query = "SELECT id, name FROM users WHERE student_id = @u";
                    using var cmd = new NpgsqlCommand(query, conn);
                    cmd.Parameters.AddWithValue("u", username);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        var dbName = reader.GetString(1);
                        if (dbName.ToLower() == password.ToLower())
                        {
                            isValid = true;
                            studentIdStr = username; // StudentId in system
                            displayName = dbName;
                        }
                    }
                }
            }

            if (isValid)
            {
                var claims = new List<Claim>
                {
                    new Claim(ClaimTypes.Name, displayName),
                    new Claim(ClaimTypes.Role, actualRole)
                };

                if (actualRole == "Faculty") claims.Add(new Claim("FacultyId", facultyIdStr));
                if (actualRole == "Student") claims.Add(new Claim("StudentId", studentIdStr));

                var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);

                await HttpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme, 
                    new ClaimsPrincipal(claimsIdentity));

                if (actualRole == "Student") return RedirectToAction("MyAttendance", "Student");
                if (actualRole == "Faculty") return RedirectToAction("Dashboard", "Faculty");
                return RedirectToAction("Students", "Admin");
            }

            ViewBag.ErrorMessage = "Invalid credentials.";
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Login", "Account");
        }
    }
}

```


---

### FaceAttendance.AdminWeb\Controllers\AdminController.cs

```cs

using System;
using System.Threading.Tasks;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FaceAttendance.AdminWeb.Controllers
{
    [Authorize(Roles = "Admin")]
    public class AdminController : Controller
    {
        private readonly IAttendanceRepository _repository;

        public AdminController(IAttendanceRepository repository)
        {
            _repository = repository;
        }

        public async Task<IActionResult> Students(string courseFilter, string yearFilter, string semesterFilter, string groupFilter)
        {
            var students = await _repository.GetAllStudentsAsync();
            
            if (!string.IsNullOrEmpty(courseFilter)) students = students.Where(s => s.Course == courseFilter);
            if (!string.IsNullOrEmpty(yearFilter)) students = students.Where(s => s.Year == yearFilter);
            if (!string.IsNullOrEmpty(semesterFilter)) students = students.Where(s => s.Semester == semesterFilter);
            if (!string.IsNullOrEmpty(groupFilter)) students = students.Where(s => s.StudentGroup == groupFilter);
            
            ViewBag.CourseFilter = courseFilter;
            ViewBag.YearFilter = yearFilter;
            ViewBag.SemesterFilter = semesterFilter;
            ViewBag.GroupFilter = groupFilter;

            return View(students);
        }

        [HttpPost]
        public async Task<IActionResult> DeleteStudent(int id)
        {
            try
            {
                await _repository.DeleteStudentAsync(id);
                TempData["SuccessMessage"] = "Student deleted successfully.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error deleting student: {ex.Message}";
            }
            
            return RedirectToAction(nameof(Students));
        }

        [HttpPost]
        public async Task<IActionResult> UpdateStudent(int id, string name, string studentId, string faceImagePath, string course, string year, string semester, string studentGroup)
        {
            try
            {
                var student = new Student
                {
                    Id = id,
                    Name = name,
                    StudentId = studentId,
                    FaceImagePath = faceImagePath,
                    Course = course,
                    Year = year,
                    Semester = semester,
                    StudentGroup = studentGroup
                };
                await _repository.UpdateStudentAsync(student);
                TempData["SuccessMessage"] = "Student details updated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error updating student: {ex.Message}";
            }

            return RedirectToAction(nameof(Students));
        }

        public async Task<IActionResult> Attendance(DateTime? dateFilter)
        {
            var records = await _repository.GetAttendanceRecordsAsync(dateFilter);
            ViewBag.SelectedDate = dateFilter?.ToString("yyyy-MM-dd");
            return View(records);
        }

        // --- FACULTY MANAGEMENT ---
        public async Task<IActionResult> Faculties()
        {
            var faculties = await _repository.GetAllFacultiesAsync();
            return View(faculties);
        }

        [HttpPost]
        public async Task<IActionResult> CreateFaculty(string username, string name, string password)
        {
            try
            {
                var faculty = new Faculty { Username = username, Name = name, PasswordHash = password };
                await _repository.CreateFacultyAsync(faculty);
                TempData["SuccessMessage"] = "Faculty account created.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error creating faculty: " + ex.Message;
            }
            return RedirectToAction(nameof(Faculties));
        }

        [HttpPost]
        public async Task<IActionResult> DeleteFaculty(int id)
        {
            try
            {
                await _repository.DeleteFacultyAsync(id);
                TempData["SuccessMessage"] = "Faculty account deleted.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error deleting faculty: " + ex.Message;
            }
            return RedirectToAction(nameof(Faculties));
        }
    }
}

```


---

### FaceAttendance.AdminWeb\Controllers\FacultyController.cs

```cs

using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FaceAttendance.AdminWeb.Controllers
{
    [Authorize(Roles = "Faculty")]
    public class FacultyController : Controller
    {
        private readonly IAttendanceRepository _repository;

        public FacultyController(IAttendanceRepository repository)
        {
            _repository = repository;
        }

        public async Task<IActionResult> Dashboard()
        {
            int facultyId = int.Parse(User.FindFirstValue("FacultyId") ?? "0");
            var sessions = await _repository.GetSessionsByFacultyIdAsync(facultyId);
            return View(sessions);
        }

        [HttpPost]
        public async Task<IActionResult> CreateSession(string course, string year, string semester, string group)
        {
            try
            {
                int facultyId = int.Parse(User.FindFirstValue("FacultyId") ?? "0");
                var session = new ClassSession
                {
                    FacultyId = facultyId,
                    Course = course,
                    Year = year,
                    Semester = semester,
                    StudentGroup = group,
                    IsActive = true,
                    StartedAt = DateTime.UtcNow
                };
                
                await _repository.CreateSessionAsync(session);
                TempData["SuccessMessage"] = "Session started. The desktop app will now capture attendance for these students.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error starting session: " + ex.Message;
            }
            return RedirectToAction(nameof(Dashboard));
        }

        [HttpPost]
        public async Task<IActionResult> EndSession(int id)
        {
            try
            {
                await _repository.EndSessionAsync(id);
                TempData["SuccessMessage"] = "Session ended successfully.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error ending session: " + ex.Message;
            }
            return RedirectToAction(nameof(Dashboard));
        }
    }
}

```


---

### FaceAttendance.AdminWeb\Controllers\HomeController.cs

```cs

using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using FaceAttendance.AdminWeb.Models;

namespace FaceAttendance.AdminWeb.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;

    public HomeController(ILogger<HomeController> logger)
    {
        _logger = logger;
    }

    public IActionResult Index()
    {
        return View();
    }

    public IActionResult Privacy()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}

```


---

### FaceAttendance.AdminWeb\Controllers\StudentController.cs

```cs

using System;
using System.Security.Claims;
using System.Threading.Tasks;
using FaceAttendance.Core.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FaceAttendance.AdminWeb.Controllers
{
    [Authorize(Roles = "Student")]
    public class StudentController : Controller
    {
        private readonly IAttendanceRepository _repository;

        public StudentController(IAttendanceRepository repository)
        {
            _repository = repository;
        }

        public async Task<IActionResult> MyAttendance()
        {
            string studentId = User.FindFirstValue("StudentId");
            if (string.IsNullOrEmpty(studentId)) return RedirectToAction("Login", "Account");

            var records = await _repository.GetAttendanceRecordsByStudentIdAsync(studentId);
            return View(records);
        }
    }
}

```


---

### FaceAttendance.AdminWeb\Models\ErrorViewModel.cs

```cs

namespace FaceAttendance.AdminWeb.Models;

public class ErrorViewModel
{
    public string? RequestId { get; set; }

    public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);
}

```


---

### FaceAttendance.AdminWeb\Views\Account\Login.cshtml

```html

@{
    ViewData["Title"] = "Admin Login";
    Layout = null; // No extra layout for login to make it stand alone
}

<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>Admin Login - FaceAttendance</title>
    <link rel="stylesheet" href="~/lib/bootstrap/dist/css/bootstrap.min.css" />
    <style>
        body {
            background-color: #f8f9fa;
            display: flex;
            align-items: center;
            padding-top: 40px;
            padding-bottom: 40px;
            height: 100vh;
        }
        .form-signin {
            width: 100%;
            max-width: 330px;
            padding: 15px;
            margin: auto;
        }
    </style>
</head>
<body class="text-center">

<main class="form-signin">
    <form asp-controller="Account" asp-action="Login" method="post">
        <h1 class="h3 mb-3 fw-normal">Face Attendance Portal</h1>

        @if (ViewBag.ErrorMessage != null)
        {
            <div class="alert alert-danger" role="alert">
                @ViewBag.ErrorMessage
            </div>
        }

        <div class="form-floating mb-3">
            <select class="form-select" id="roleSelect" name="role" onchange="updateLabels()">
                <option value="Admin">Administrator</option>
                <option value="Faculty">Faculty</option>
                <option value="Student">Student (Check Attendance)</option>
            </select>
            <label for="roleSelect">Login As</label>
        </div>

        <div class="form-floating mb-3">
            <input type="text" class="form-control" id="floatingInput" name="username" placeholder="Username" required>
            <label for="floatingInput" id="usernameLabel">Username</label>
        </div>
        <div class="form-floating mb-3">
            <input type="password" class="form-control" id="floatingPassword" name="password" placeholder="Password" required>
            <label for="floatingPassword" id="passwordLabel">Password</label>
        </div>

        <button class="w-100 btn btn-lg btn-primary mb-3" type="submit">Sign in</button>
        <p class="mt-5 mb-3 text-muted"> Face Attendance System &copy; @DateTime.Now.Year</p>
    </form>
</main>

<script src="~/lib/bootstrap/dist/js/bootstrap.bundle.min.js"></script>
<script>
    function updateLabels() {
        var role = document.getElementById("roleSelect").value;
        var uLabel = document.getElementById("usernameLabel");
        var pLabel = document.getElementById("passwordLabel");
        var pInput = document.getElementById("floatingPassword");
        
        if (role === 'Student') {
            uLabel.innerText = "Student ID";
            pLabel.innerText = "Full Name";
            pInput.type = "text";
        } else {
            uLabel.innerText = "Username";
            pLabel.innerText = "Password";
            pInput.type = "password";
        }
    }
</script>
</body>
</html>

```


---

### FaceAttendance.AdminWeb\Views\Admin\Attendance.cshtml

```html

@model IEnumerable<FaceAttendance.Core.Models.AttendanceRecord>
@{
    ViewData["Title"] = "Attendance Logs";
}

<div class="d-flex justify-content-between flex-wrap flex-md-nowrap align-items-center pt-3 pb-2 mb-3 border-bottom">
    <h1 class="h2">Attendance Logs</h1>
    
    <div class="btn-toolbar mb-2 mb-md-0">
        <form asp-action="Attendance" method="get" class="d-flex bg-light p-2 rounded border">
            <input type="date" name="dateFilter" value="@ViewBag.SelectedDate" class="form-control me-2" />
            <button type="submit" class="btn btn-primary">Filter</button>
            <a asp-action="Attendance" class="btn btn-outline-secondary ms-2">Clear</a>
        </form>
    </div>
</div>

<div class="table-responsive">
    <table class="table table-striped table-hover align-middle">
        <thead class="table-dark">
            <tr>
                <th>Date</th>
                <th>Time</th>
                <th>Student Name</th>
                <th>Student ID</th>
                <th>Status</th>
            </tr>
        </thead>
        <tbody>
            @foreach (var record in Model)
            {
                <tr>
                    <td>@record.Date.ToString("yyyy-MM-dd")</td>
                    <td>@record.Time.ToString(@"hh\:mm\:ss")</td>
                    <td class="fw-bold">@record.StudentName</td>
                    <td>@record.StudentId</td>
                    <td>
                        <span class="badge bg-success">@record.Status</span>
                    </td>
                </tr>
            }
            @if (!Model.Any())
            {
                <tr>
                    <td colspan="5" class="text-center text-muted py-4">No attendance records found.</td>
                </tr>
            }
        </tbody>
    </table>
</div>

```


---

### FaceAttendance.AdminWeb\Views\Admin\Faculties.cshtml

```html

@model IEnumerable<FaceAttendance.Core.Models.Faculty>
@{
    ViewData["Title"] = "Faculty Management";
}

<div class="d-flex justify-content-between flex-wrap flex-md-nowrap align-items-center pt-3 pb-2 mb-3 border-bottom">
    <h1 class="h2">Faculty Management</h1>
</div>

@if (TempData["SuccessMessage"] != null)
{
    <div class="alert alert-success">@TempData["SuccessMessage"]</div>
}
@if (TempData["ErrorMessage"] != null)
{
    <div class="alert alert-danger">@TempData["ErrorMessage"]</div>
}

<div class="card mb-4">
    <div class="card-header bg-dark text-white">Create New Faculty User</div>
    <div class="card-body">
        <form asp-action="CreateFaculty" method="post" class="row gx-3 gy-2 align-items-center">
            <div class="col-sm-3">
                <label class="visually-hidden" for="name">Name</label>
                <input type="text" class="form-control" name="name" id="name" placeholder="Full Name" required>
            </div>
            <div class="col-sm-3">
                <label class="visually-hidden" for="username">Username</label>
                <input type="text" class="form-control" name="username" id="username" placeholder="Username" required>
            </div>
            <div class="col-sm-3">
                <label class="visually-hidden" for="password">Password</label>
                <input type="password" class="form-control" name="password" id="password" placeholder="Password" required>
            </div>
            <div class="col-auto">
                <button type="submit" class="btn btn-primary">Create Faculty</button>
            </div>
        </form>
    </div>
</div>

<div class="table-responsive">
    <table class="table table-striped table-hover align-middle">
        <thead class="table-dark">
            <tr>
                <th>ID</th>
                <th>Name</th>
                <th>Username</th>
                <th>Actions</th>
            </tr>
        </thead>
        <tbody>
            @foreach (var faculty in Model)
            {
                <tr>
                    <td>@faculty.Id</td>
                    <td>@faculty.Name</td>
                    <td>@faculty.Username</td>
                    <td>
                        <form asp-action="DeleteFaculty" method="post" class="d-inline" onsubmit="return confirm('Are you sure you want to delete @faculty.Name?');">
                            <input type="hidden" name="id" value="@faculty.Id" />
                            <button type="submit" class="btn btn-sm btn-danger">Delete</button>
                        </form>
                    </td>
                </tr>
            }
        </tbody>
    </table>
</div>

```


---

### FaceAttendance.AdminWeb\Views\Admin\Students.cshtml

```html

@model IEnumerable<FaceAttendance.Core.Models.Student>
@{
    ViewData["Title"] = "Student Management";
}

<div class="d-flex justify-content-between flex-wrap flex-md-nowrap align-items-center pt-3 pb-2 mb-3 border-bottom">
    <h1 class="h2">Student Management</h1>
</div>

<div class="card mb-4">
    <div class="card-body">
        <form method="get" asp-action="Students" class="row gx-3 gy-2 align-items-center">
            <div class="col-sm-2">
                <input type="text" class="form-control" name="courseFilter" placeholder="Course" value="@ViewBag.CourseFilter">
            </div>
            <div class="col-sm-2">
                <input type="text" class="form-control" name="yearFilter" placeholder="Year" value="@ViewBag.YearFilter">
            </div>
            <div class="col-sm-2">
                <input type="text" class="form-control" name="semesterFilter" placeholder="Semester" value="@ViewBag.SemesterFilter">
            </div>
            <div class="col-sm-2">
                <input type="text" class="form-control" name="groupFilter" placeholder="Group" value="@ViewBag.GroupFilter">
            </div>
            <div class="col-auto">
                <button type="submit" class="btn btn-primary">Filter</button>
                <a asp-action="Students" class="btn btn-secondary">Clear</a>
            </div>
        </form>
    </div>
</div>

@if (TempData["SuccessMessage"] != null)
{
    <div class="alert alert-success">@TempData["SuccessMessage"]</div>
}
@if (TempData["ErrorMessage"] != null)
{
    <div class="alert alert-danger">@TempData["ErrorMessage"]</div>
}

<div class="table-responsive">
    <table class="table table-striped table-hover align-middle">
        <thead class="table-dark">
            <tr>
                <th>Name</th>
                <th>Student ID</th>
                <th>Course</th>
                <th>Year</th>
                <th>Sem</th>
                <th>Group</th>
                <th>Registered Date</th>
                <th>Actions</th>
            </tr>
        </thead>
        <tbody>
            @foreach (var student in Model)
            {
                <tr>
                    <td>
                        <input type="text" name="name" value="@student.Name" form="update-form-@student.Id" class="form-control form-control-sm me-2" required />
                    </td>
                    <td>
                        <input type="text" name="studentId" value="@student.StudentId" form="update-form-@student.Id" class="form-control form-control-sm me-2" required />
                    </td>
                    <td>
                        <input type="text" name="course" value="@student.Course" form="update-form-@student.Id" class="form-control form-control-sm me-2" />
                    </td>
                    <td>
                        <input type="text" name="year" value="@student.Year" form="update-form-@student.Id" class="form-control form-control-sm me-2" />
                    </td>
                    <td>
                        <input type="text" name="semester" value="@student.Semester" form="update-form-@student.Id" class="form-control form-control-sm me-2" />
                    </td>
                    <td>
                        <input type="text" name="studentGroup" value="@student.StudentGroup" form="update-form-@student.Id" class="form-control form-control-sm me-2" />
                    </td>
                    <td>@student.CreatedAt.ToString("g")</td>
                    <td>
                        <!-- Update Form -->
                        <form id="update-form-@student.Id" asp-action="UpdateStudent" method="post" class="d-inline">
                            <input type="hidden" name="id" value="@student.Id" />
                            <input type="hidden" name="faceImagePath" value="@student.FaceImagePath" />
                            <button type="submit" class="btn btn-sm btn-success me-2">Save</button>
                        </form>
                        
                        <!-- Delete Form -->
                        <form asp-action="DeleteStudent" method="post" class="d-inline" onsubmit="return confirm('Are you sure you want to delete @student.Name?');">
                            <input type="hidden" name="id" value="@student.Id" />
                            <button type="submit" class="btn btn-sm btn-danger">Delete</button>
                        </form>
                    </td>
                </tr>
            }
        </tbody>
    </table>
</div>

```


---

### FaceAttendance.AdminWeb\Views\Faculty\Dashboard.cshtml

```html

@model IEnumerable<FaceAttendance.Core.Models.ClassSession>
@{
    ViewData["Title"] = "Faculty Dashboard";
}

<div class="d-flex justify-content-between flex-wrap flex-md-nowrap align-items-center pt-3 pb-2 mb-3 border-bottom">
    <h1 class="h2">Manage Sessions</h1>
</div>

@if (TempData["SuccessMessage"] != null)
{
    <div class="alert alert-success">@TempData["SuccessMessage"]</div>
}
@if (TempData["ErrorMessage"] != null)
{
    <div class="alert alert-danger">@TempData["ErrorMessage"]</div>
}

<div class="card mb-4">
    <div class="card-header bg-success text-white">Start a New Attendance Session</div>
    <div class="card-body">
        <form asp-action="CreateSession" method="post" class="row gx-3 gy-2 align-items-center">
            <div class="col-sm-2">
                <label class="visually-hidden" for="course">Course</label>
                <input type="text" class="form-control" name="course" id="course" placeholder="Course (e.g. CSE)" required>
            </div>
            <div class="col-sm-2">
                <label class="visually-hidden" for="year">Year</label>
                <input type="text" class="form-control" name="year" id="year" placeholder="Year" required>
            </div>
            <div class="col-sm-2">
                <label class="visually-hidden" for="semester">Semester</label>
                <input type="text" class="form-control" name="semester" id="semester" placeholder="Semester" required>
            </div>
            <div class="col-sm-3">
                <label class="visually-hidden" for="group">Group</label>
                <input type="text" class="form-control" name="group" id="group" placeholder="Group (e.g. Regular)" required>
            </div>
            <div class="col-auto">
                <button type="submit" class="btn btn-primary">Open Session</button>
            </div>
        </form>
    </div>
</div>

<h3>Recent Sessions</h3>
<div class="table-responsive">
    <table class="table table-striped">
        <thead class="table-dark">
            <tr>
                <th>ID</th>
                <th>Course / Year / Sem / Group</th>
                <th>Status</th>
                <th>Started At</th>
                <th>Ended At</th>
                <th>Action</th>
            </tr>
        </thead>
        <tbody>
            @foreach (var session in Model)
            {
                <tr>
                    <td>@session.Id</td>
                    <td>@session.Course / @session.Year / @session.Semester / @session.StudentGroup</td>
                    <td>
                        @if (session.IsActive)
                        {
                            <span class="badge bg-success">Active</span>
                        }
                        else
                        {
                            <span class="badge bg-secondary">Closed</span>
                        }
                    </td>
                    <td>@session.StartedAt.ToLocalTime().ToString("g")</td>
                    <td>@(session.EndedAt?.ToLocalTime().ToString("g") ?? "-")</td>
                    <td>
                        @if (session.IsActive)
                        {
                            <form asp-action="EndSession" method="post">
                                <input type="hidden" name="id" value="@session.Id" />
                                <button type="submit" class="btn btn-sm btn-danger">End Session</button>
                            </form>
                        }
                    </td>
                </tr>
            }
        </tbody>
    </table>
</div>

```


---

### FaceAttendance.AdminWeb\Views\Home\Index.cshtml

```html

@{
    ViewData["Title"] = "Home Page";
}

<div class="text-center">
    <h1 class="display-4">Welcome</h1>
    <p>Learn about <a href="https://learn.microsoft.com/aspnet/core">building Web apps with ASP.NET Core</a>.</p>
</div>

```


---

### FaceAttendance.AdminWeb\Views\Home\Privacy.cshtml

```html

@{
    ViewData["Title"] = "Privacy Policy";
}
<h1>@ViewData["Title"]</h1>

<p>Use this page to detail your site's privacy policy.</p>

```


---

### FaceAttendance.AdminWeb\Views\Shared\Error.cshtml

```html

@model ErrorViewModel
@{
    ViewData["Title"] = "Error";
}

<h1 class="text-danger">Error.</h1>
<h2 class="text-danger">An error occurred while processing your request.</h2>

@if (Model.ShowRequestId)
{
    <p>
        <strong>Request ID:</strong> <code>@Model.RequestId</code>
    </p>
}

<h3>Development Mode</h3>
<p>
    Swapping to <strong>Development</strong> environment will display more detailed information about the error that occurred.
</p>
<p>
    <strong>The Development environment shouldn't be enabled for deployed applications.</strong>
    It can result in displaying sensitive information from exceptions to end users.
    For local debugging, enable the <strong>Development</strong> environment by setting the <strong>ASPNETCORE_ENVIRONMENT</strong> environment variable to <strong>Development</strong>
    and restarting the app.
</p>

```


---

### FaceAttendance.AdminWeb\Views\Shared\_Layout.cshtml

```html

<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>@ViewData["Title"] - Admin Panel</title>
    <link rel="stylesheet" href="~/lib/bootstrap/dist/css/bootstrap.min.css" />
    <link rel="stylesheet" href="~/css/site.css" asp-append-version="true" />
    <style>
        body { font-size: .875rem; background-color: #f8f9fa; }
        .sidebar { position: fixed; top: 0; bottom: 0; left: 0; z-index: 100; padding: 48px 0 0; box-shadow: inset -1px 0 0 rgba(0, 0, 0, .1); }
        .sidebar .nav-link { font-weight: 500; color: #333; }
        .sidebar .nav-link.active { color: #2470dc; }
        .main-content { margin-left: 200px; padding: 20px; }
        .navbar-brand { font-weight: bold; padding: .75rem 1rem; font-size: 1rem; box-shadow: inset -1px 0 0 rgba(0, 0, 0, .25); }
    </style>
</head>
<body>
    <header class="navbar navbar-dark sticky-top bg-dark flex-md-nowrap p-0 shadow">
        <a class="navbar-brand col-md-3 col-lg-2 me-0 px-3 fs-6" href="/">Campus Connect Admin</a>
        <div class="navbar-nav">
            <div class="nav-item text-nowrap">
                <form asp-controller="Account" asp-action="Logout" method="post" style="display:inline;">
                    <button type="submit" class="nav-link px-3 btn btn-link text-white" style="text-decoration: none;">Sign out</button>
                </form>
            </div>
        </div>
    </header>

    <div class="container-fluid">
        <div class="row">
            <nav id="sidebarMenu" class="col-md-3 col-lg-2 d-md-block bg-light sidebar collapse">
                <div class="position-sticky pt-3 sidebar-sticky">
                    <ul class="nav flex-column">
                        @if (User.IsInRole("Admin"))
                        {
                            <li class="nav-item">
                                <a class="nav-link" aria-current="page" href="/Admin/Students">
                                    Students Manager
                                </a>
                            </li>
                            <li class="nav-item">
                                <a class="nav-link" href="/Admin/Attendance">
                                    Attendance Logs
                                </a>
                            </li>
                            <li class="nav-item">
                                <a class="nav-link" href="/Admin/Faculties">
                                    Manage Faculties
                                </a>
                            </li>
                        }
                        
                        @if (User.IsInRole("Faculty"))
                        {
                            <li class="nav-item">
                                <a class="nav-link" href="/Faculty/Dashboard">
                                    Manage Sessions
                                </a>
                            </li>
                        }

                        @if (User.IsInRole("Student"))
                        {
                            <li class="nav-item">
                                <a class="nav-link" href="/Student/MyAttendance">
                                    My Attendance
                                </a>
                            </li>
                        }
                    </ul>
                </div>
            </nav>

            <main class="col-md-9 ms-sm-auto col-lg-10 px-md-4 main-content">
                @RenderBody()
            </main>
        </div>
    </div>

    <script src="~/lib/jquery/dist/jquery.min.js"></script>
    <script src="~/lib/bootstrap/dist/js/bootstrap.bundle.min.js"></script>
    <script src="~/js/site.js" asp-append-version="true"></script>
    @await RenderSectionAsync("Scripts", required: false)
</body>
</html>

```


---

### FaceAttendance.AdminWeb\Views\Shared\_Layout.cshtml.css

```css

/* Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
for details on configuring this project to bundle and minify static web assets. */

a.navbar-brand {
  white-space: normal;
  text-align: center;
  word-break: break-all;
}

a {
  color: #0077cc;
}

.btn-primary {
  color: #fff;
  background-color: #1b6ec2;
  border-color: #1861ac;
}

.nav-pills .nav-link.active, .nav-pills .show > .nav-link {
  color: #fff;
  background-color: #1b6ec2;
  border-color: #1861ac;
}

.border-top {
  border-top: 1px solid #e5e5e5;
}
.border-bottom {
  border-bottom: 1px solid #e5e5e5;
}

.box-shadow {
  box-shadow: 0 .25rem .75rem rgba(0, 0, 0, .05);
}

button.accept-policy {
  font-size: 1rem;
  line-height: inherit;
}

.footer {
  position: absolute;
  bottom: 0;
  width: 100%;
  white-space: nowrap;
  line-height: 60px;
}

```


---

### FaceAttendance.AdminWeb\Views\Shared\_ValidationScriptsPartial.cshtml

```html

<script src="~/lib/jquery-validation/dist/jquery.validate.min.js"></script>
<script src="~/lib/jquery-validation-unobtrusive/jquery.validate.unobtrusive.min.js"></script>

```


---

### FaceAttendance.AdminWeb\Views\Student\MyAttendance.cshtml

```html

@model IEnumerable<FaceAttendance.Core.Models.AttendanceRecord>
@{
    ViewData["Title"] = "My Attendance";
}

<div class="d-flex justify-content-between flex-wrap flex-md-nowrap align-items-center pt-3 pb-2 mb-3 border-bottom">
    <h1 class="h2">My Attendance Record</h1>
</div>

@if (TempData["SuccessMessage"] != null)
{
    <div class="alert alert-success">@TempData["SuccessMessage"]</div>
}

<div class="table-responsive">
    <table class="table table-striped table-hover align-middle">
        <thead class="table-dark">
            <tr>
                <th>Date</th>
                <th>Time</th>
                <th>Status</th>
            </tr>
        </thead>
        <tbody>
            @foreach (var record in Model)
            {
                <tr>
                    <td>@record.Date.ToString("yyyy-MM-dd")</td>
                    <td>@record.Time.ToString("hh\\:mm\\:ss")</td>
                    <td>
                        <span class="badge bg-success">@record.Status</span>
                    </td>
                </tr>
            }
        </tbody>
    </table>
</div>

```


---

### FaceAttendance.AdminWeb\Views\_ViewImports.cshtml

```html

@using FaceAttendance.AdminWeb
@using FaceAttendance.AdminWeb.Models
@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers

```


---

### FaceAttendance.AdminWeb\Views\_ViewStart.cshtml

```html

@{
    Layout = "_Layout";
}

```


---

### FaceAttendance.AdminWeb\wwwroot\css\site.css

```css

html {
  font-size: 14px;
}

@media (min-width: 768px) {
  html {
    font-size: 16px;
  }
}

.btn:focus, .btn:active:focus, .btn-link.nav-link:focus, .form-control:focus, .form-check-input:focus {
  box-shadow: 0 0 0 0.1rem white, 0 0 0 0.25rem #258cfb;
}

html {
  position: relative;
  min-height: 100%;
}

body {
  margin-bottom: 60px;
}

```


---

### FaceAttendance.AdminWeb\wwwroot\js\site.js

```js

// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.

```


---

### FaceAttendance.AdminWeb\Program.cs

```cs

using System.IO;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Data.Repositories;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

builder.Services.AddAuthentication(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/Login";
    });

builder.Services.AddSingleton<IAttendanceRepository, AttendanceRepository>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// app.UseHttpsRedirection();
app.UseStaticFiles();

// Expose the Desktop "img" folder as a static path so the Web app can render the face thumbnails
var imgPath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "FaceAttendance.UI", "img"));
if (Directory.Exists(imgPath))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(imgPath),
        RequestPath = "/img"
    });
}

app.UseRouting();

// Authentication MUST come before Authorization
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Admin}/{action=Students}/{id?}");

app.Run();

```


---

### FaceAttendance.Core\Interfaces\IAttendanceRepository.cs

```cs

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FaceAttendance.Core.Models;

namespace FaceAttendance.Core.Interfaces
{
    public interface IAttendanceRepository
    {
        Task<int> AddStudentAsync(Student student);
        Task<IEnumerable<Student>> GetAllStudentsAsync(); // Load all for in-memory matching
        Task<Student?> GetStudentByStudentIdAsync(string studentId);
        Task UpdateStudentAsync(Student student);
        Task DeleteStudentAsync(int id);
        
        Task MarkAttendanceAsync(AttendanceRecord record);
        Task<bool> HasAttendanceForDateAsync(int studentId, DateTime date);
        Task<IEnumerable<AttendanceRecord>> GetAttendanceRecordsAsync(DateTime? date = null);
        Task<IEnumerable<AttendanceRecord>> GetAttendanceRecordsByStudentIdAsync(string studentId);

        // Faculties
        Task<int> CreateFacultyAsync(Faculty faculty);
        Task<IEnumerable<Faculty>> GetAllFacultiesAsync();
        Task<Faculty?> GetFacultyByUsernameAsync(string username);
        Task DeleteFacultyAsync(int id);

        // Sessions
        Task<int> CreateSessionAsync(ClassSession session);
        Task EndSessionAsync(int id);
        Task<IEnumerable<ClassSession>> GetActiveSessionsAsync();
        Task<IEnumerable<ClassSession>> GetSessionsByFacultyIdAsync(int facultyId);
    }
}

```


---

### FaceAttendance.Core\Interfaces\ICameraService.cs

```cs

using System;
using System.Threading.Tasks;

namespace FaceAttendance.Core.Interfaces
{
    public interface ICameraService
    {
        void StartService();
        void StopService();
        bool IsRunning { get; }
        
        event EventHandler<byte[]> FrameCaptured; // Returns JPEG or Bitmap data
    }
}

```


---

### FaceAttendance.Core\Interfaces\IFaceRecognitionService.cs

```cs

using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;

namespace FaceAttendance.Core.Interfaces
{
    public record FaceDetectionResult(Rectangle Box, PointF[] Landmarks, float Score);

    public interface IFaceRecognitionService
    {
        Task<List<FaceDetectionResult>> DetectFacesAsync(byte[] imageBytes);
        Task<byte[]> GenerateEmbeddingAsync(byte[] imageBytes, FaceDetectionResult face);
        float CalculateSimilarity(byte[] embedding1, byte[] embedding2);
    }
}

```


---

### FaceAttendance.Core\Models\AttendanceRecord.cs

```cs

using System;

namespace FaceAttendance.Core.Models
{
    public class AttendanceRecord
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public int? SessionId { get; set; }
        public string StudentName { get; set; } = string.Empty; // For display convenience
        public string StudentId { get; set; } = string.Empty; // For display convenience
        public DateTime Date { get; set; }
        public TimeSpan Time { get; set; }
        public string Status { get; set; } = "Present";
    }
}

```


---

### FaceAttendance.Core\Models\ClassSession.cs

```cs

using System;

namespace FaceAttendance.Core.Models
{
    public class ClassSession
    {
        public int Id { get; set; }
        public int FacultyId { get; set; }
        public string? Course { get; set; }
        public string? Year { get; set; }
        public string? Semester { get; set; }
        public string? StudentGroup { get; set; }
        public bool IsActive { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
    }
}

```


---

### FaceAttendance.Core\Models\Faculty.cs

```cs

using System;

namespace FaceAttendance.Core.Models
{
    public class Faculty
    {
        public int Id { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string PasswordHash { get; set; } = string.Empty;
    }
}

```


---

### FaceAttendance.Core\Models\Student.cs

```cs

using System;

namespace FaceAttendance.Core.Models
{
    public class Student
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string StudentId { get; set; } = string.Empty;
        public byte[]? FaceEmbedding { get; set; }
        public string? FaceImagePath { get; set; }
        public string? Course { get; set; }
        public string? Year { get; set; }
        public string? Semester { get; set; }
        public string? StudentGroup { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}

```


---

### FaceAttendance.Data\Repositories\AttendanceRepository.cs

```cs

using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Dapper;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Core.Models;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace FaceAttendance.Data.Repositories
{
    public class AttendanceRepository : IAttendanceRepository
    {
        private readonly string _connectionString;

        public AttendanceRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") 
                ?? throw new ArgumentNullException("Connection string 'DefaultConnection' not found.");
                
            // Auto-migrate schema changes
            using var connection = CreateConnection();
            try { connection.Execute("ALTER TABLE users ADD COLUMN IF NOT EXISTS face_image_path TEXT;"); } catch { }
        }

        private IDbConnection CreateConnection()
        {
            return new NpgsqlConnection(_connectionString);
        }

        public async Task<int> AddStudentAsync(Student student)
        {
            const string sql = @"
                INSERT INTO users (name, student_id, embedding, face_image_path, course, year, semester, student_group, created_at)
                VALUES (@Name, @StudentId, @FaceEmbedding, @FaceImagePath, @Course, @Year, @Semester, @StudentGroup, @CreatedAt)
                RETURNING id;";

            using var connection = CreateConnection();
            return await connection.ExecuteScalarAsync<int>(sql, student);
        }

        public async Task<IEnumerable<Student>> GetAllStudentsAsync()
        {
            const string sql = "SELECT id, name, student_id as StudentId, embedding as FaceEmbedding, face_image_path as FaceImagePath, course, year, semester, student_group as StudentGroup, created_at as CreatedAt FROM users;";
            using var connection = CreateConnection();
            return await connection.QueryAsync<Student>(sql);
        }
        
        public async Task<Student?> GetStudentByStudentIdAsync(string studentId)
        {
             const string sql = "SELECT id, name, student_id as StudentId, embedding as FaceEmbedding, face_image_path as FaceImagePath, course, year, semester, student_group as StudentGroup, created_at as CreatedAt FROM users WHERE student_id = @StudentId;";
             using var connection = CreateConnection();
             return await connection.QuerySingleOrDefaultAsync<Student>(sql, new { StudentId = studentId });
        }

        public async Task MarkAttendanceAsync(AttendanceRecord record)
        {
            const string sql = @"
                INSERT INTO attendance (user_id, session_id, date, time, status)
                VALUES (@UserId, @SessionId, @Date, @Time, @Status);";

            using var connection = CreateConnection();
            await connection.ExecuteAsync(sql, new 
            {
                record.UserId,
                record.SessionId,
                Date = record.Date.Date, // Ensure only date part
                record.Time,
                record.Status
            });
        }

        public async Task<bool> HasAttendanceForDateAsync(int userId, DateTime date)
        {
            const string sql = "SELECT COUNT(1) FROM attendance WHERE user_id = @UserId AND date = @Date;";
            using var connection = CreateConnection();
            var count = await connection.ExecuteScalarAsync<int>(sql, new { UserId = userId, Date = date.Date });
            return count > 0;
        }

        public async Task UpdateStudentAsync(Student student)
        {
            const string sql = @"
                UPDATE users 
                SET name = @Name, student_id = @StudentId, face_image_path = @FaceImagePath, course = @Course, year = @Year, semester = @Semester, student_group = @StudentGroup
                WHERE id = @Id;";
            using var connection = CreateConnection();
            await connection.ExecuteAsync(sql, student);
        }

        public async Task DeleteStudentAsync(int id)
        {
            const string sql = @"
                DELETE FROM attendance WHERE user_id = @Id;
                DELETE FROM users WHERE id = @Id;";
            using var connection = CreateConnection();
            await connection.ExecuteAsync(sql, new { Id = id });
        }

        public async Task<IEnumerable<AttendanceRecord>> GetAttendanceRecordsAsync(DateTime? date = null)
        {
            string sql = @"
                SELECT a.id, a.user_id as UserId, a.session_id as SessionId, u.name as StudentName, u.student_id as StudentId, a.date, a.time, a.status
                FROM attendance a
                JOIN users u ON a.user_id = u.id";
            
            if (date.HasValue)
            {
                sql += " WHERE a.date = @Date";
            }
            
            sql += " ORDER BY a.date DESC, a.time DESC;";

            using var connection = CreateConnection();
            return await connection.QueryAsync<AttendanceRecord>(sql, new { Date = date?.Date });
        }

        public async Task<IEnumerable<AttendanceRecord>> GetAttendanceRecordsByStudentIdAsync(string studentId)
        {
            string sql = @"
                SELECT a.id, a.user_id as UserId, a.session_id as SessionId, u.name as StudentName, u.student_id as StudentId, a.date, a.time, a.status
                FROM attendance a
                JOIN users u ON a.user_id = u.id
                WHERE u.student_id = @StudentId
                ORDER BY a.date DESC, a.time DESC;";
            using var connection = CreateConnection();
            return await connection.QueryAsync<AttendanceRecord>(sql, new { StudentId = studentId });
        }

        // Faculties
        public async Task<int> CreateFacultyAsync(Faculty faculty)
        {
            const string sql = @"INSERT INTO faculties (username, password_hash, name) VALUES (@Username, @PasswordHash, @Name) RETURNING id;";
            using var connection = CreateConnection();
            return await connection.ExecuteScalarAsync<int>(sql, faculty);
        }

        public async Task<IEnumerable<Faculty>> GetAllFacultiesAsync()
        {
            const string sql = "SELECT id, username as Username, password_hash as PasswordHash, name as Name FROM faculties;";
            using var connection = CreateConnection();
            return await connection.QueryAsync<Faculty>(sql);
        }

        public async Task<Faculty?> GetFacultyByUsernameAsync(string username)
        {
            const string sql = "SELECT id, username as Username, password_hash as PasswordHash, name as Name FROM faculties WHERE username = @Username;";
            using var connection = CreateConnection();
            return await connection.QuerySingleOrDefaultAsync<Faculty>(sql, new { Username = username });
        }

        public async Task DeleteFacultyAsync(int id)
        {
            const string sql = "DELETE FROM faculties WHERE id = @Id;";
            using var connection = CreateConnection();
            await connection.ExecuteAsync(sql, new { Id = id });
        }

        // Sessions
        public async Task<int> CreateSessionAsync(ClassSession session)
        {
            const string sql = @"
                INSERT INTO sessions (faculty_id, course, year, semester, student_group, is_active, started_at)
                VALUES (@FacultyId, @Course, @Year, @Semester, @StudentGroup, @IsActive, @StartedAt)
                RETURNING id;";
            using var connection = CreateConnection();
            return await connection.ExecuteScalarAsync<int>(sql, session);
        }

        public async Task EndSessionAsync(int id)
        {
            const string sql = "UPDATE sessions SET is_active = false, ended_at = CURRENT_TIMESTAMP WHERE id = @Id;";
            using var connection = CreateConnection();
            await connection.ExecuteAsync(sql, new { Id = id });
        }

        public async Task<IEnumerable<ClassSession>> GetActiveSessionsAsync()
        {
            const string sql = "SELECT id as Id, faculty_id as FacultyId, course as Course, year as Year, semester as Semester, student_group as StudentGroup, is_active as IsActive, started_at as StartedAt FROM sessions WHERE is_active = true;";
            using var connection = CreateConnection();
            return await connection.QueryAsync<ClassSession>(sql);
        }

        public async Task<IEnumerable<ClassSession>> GetSessionsByFacultyIdAsync(int facultyId)
        {
            const string sql = "SELECT id as Id, faculty_id as FacultyId, course as Course, year as Year, semester as Semester, student_group as StudentGroup, is_active as IsActive, started_at as StartedAt, ended_at as EndedAt FROM sessions WHERE faculty_id = @FacultyId ORDER BY started_at DESC;";
            using var connection = CreateConnection();
            return await connection.QueryAsync<ClassSession>(sql, new { FacultyId = facultyId });
        }
    }
}

```


---

### FaceAttendance.Services\AttendanceService.cs

```cs

using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Core.Models;

namespace FaceAttendance.Services
{
    public class AttendanceService
    {
        private readonly IAttendanceRepository _repository;
        private readonly IFaceRecognitionService _recognitionService;
        
        private List<Student> _cachedStudents = new();

        public AttendanceService(IAttendanceRepository repository, IFaceRecognitionService recognitionService)
        {
            _repository = repository;
            _recognitionService = recognitionService;
        }

        public async Task RefreshStudentCacheAsync()
        {
            var students = await _repository.GetAllStudentsAsync();
            _cachedStudents = students.ToList();
        }

        public async Task DeleteStudentAsync(int id)
        {
            await _repository.DeleteStudentAsync(id);
            _cachedStudents.RemoveAll(s => s.Id == id);
            
            // Note: In a production app, we would also delete the physical image file
            // but for simplicity we can leave it or add cleanup later.
        }

        public async Task<Student> RegisterStudentAsync(string name, string studentId, string course, string year, string semester, string group, byte[] faceImage)
        {
            // 1. Detect Face
            var detections = await _recognitionService.DetectFacesAsync(faceImage);
            if (detections.Count == 0) throw new Exception("No face detected.");
            if (detections.Count > 1) throw new Exception("Multiple faces detected. Please show only one face.");

            var face = detections.First();
            if (face.Score < 0.6) throw new Exception("Face quality too low.");

            // 2. Generate Embedding
            var embedding = await _recognitionService.GenerateEmbeddingAsync(faceImage, face);
            if (embedding.Length == 0) throw new Exception("Could not generate face embedding.");
            
            // 2b. Prevent Duplicates
            if (_cachedStudents.Count == 0) await RefreshStudentCacheAsync();
            const float Threshold = 0.25f;
            foreach (var existingStudent in _cachedStudents)
            {
                if (existingStudent.FaceEmbedding == null) continue;
                var score = _recognitionService.CalculateSimilarity(embedding, existingStudent.FaceEmbedding);
                if (score > Threshold)
                {
                    throw new Exception($"Registration failed: This person is already registered as '{existingStudent.Name}'.");
                }
            }

            // 3. Save Thumbnail
            string imgFolder = "img";
            if (!Directory.Exists(imgFolder)) Directory.CreateDirectory(imgFolder);
            string imgPath = Path.Combine(imgFolder, $"{Guid.NewGuid()}.jpg");
            
            try 
            {
                using var ms = new MemoryStream(faceImage);
                using var bmp = new Bitmap(ms);
                var rect = face.Box;
                rect.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    using var crop = bmp.Clone(rect, bmp.PixelFormat);
                    crop.Save(imgPath, System.Drawing.Imaging.ImageFormat.Jpeg);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not save thumbnail: {ex.Message}");
                imgPath = ""; // fallback
            }

            var student = new Student
            {
                Name = name,
                StudentId = studentId,
                Course = course,
                Year = year,
                Semester = semester,
                StudentGroup = group,
                FaceEmbedding = embedding,
                FaceImagePath = imgPath,
                CreatedAt = DateTime.UtcNow
            };

            student.Id = await _repository.AddStudentAsync(student);
            _cachedStudents.Add(student);
            return student;
        }

        public async Task<List<(Student? Student, bool AlreadyMarked, string SessionStatus, float Confidence, FaceDetectionResult Face)>> ProcessFrameAsync(byte[] frameBytes)
        {
            if (_cachedStudents.Count == 0) await RefreshStudentCacheAsync();

            var results = new List<(Student?, bool, string, float, FaceDetectionResult)>();
            
            // 1. Detect Faces
            var detections = await _recognitionService.DetectFacesAsync(frameBytes);
            
            foreach (var face in detections)
            {
                if (face.Score < 0.5) continue;

                // 2. Generate Embedding
                var embedding = await _recognitionService.GenerateEmbeddingAsync(frameBytes, face);
                
                // 3. Match
                Student? bestMatch = null;
                float maxScore = 0;
                const float Threshold = 0.25f; // ArcFace cosine similarity often falls into 0.3-0.5 range for positive matches in wild environments

                foreach (var student in _cachedStudents)
                {
                    if (student.FaceEmbedding == null) continue;
                    
                    var score = _recognitionService.CalculateSimilarity(embedding, student.FaceEmbedding);
                    if (score > maxScore)
                    {
                        maxScore = score;
                        bestMatch = student;
                    }
                }

                bool alreadyMarked = false;
                if (bestMatch != null && maxScore > Threshold)
                {
                    // Check active session for this student
                    var activeSessions = await _repository.GetActiveSessionsAsync();
                    var matchingSession = activeSessions.FirstOrDefault(s => 
                        (string.IsNullOrEmpty(s.Course) || s.Course == bestMatch.Course) &&
                        (string.IsNullOrEmpty(s.Year) || s.Year == bestMatch.Year) &&
                        (string.IsNullOrEmpty(s.Semester) || s.Semester == bestMatch.Semester) &&
                        (string.IsNullOrEmpty(s.StudentGroup) || s.StudentGroup == bestMatch.StudentGroup));

                    if (matchingSession == null)
                    {
                        // Found a face, but no active session allows them to mark attendance
                        results.Add((bestMatch, false, "No Active Session", maxScore, face)); // Will show scanning instead of false attendance
                        continue;
                    }

                    // Check if already marked
                    var today = DateTime.Today;
                    alreadyMarked = await _repository.HasAttendanceForDateAsync(bestMatch.Id, today);
                    
                    if (!alreadyMarked)
                    {
                        await _repository.MarkAttendanceAsync(new AttendanceRecord
                        {
                            UserId = bestMatch.Id,
                            SessionId = matchingSession.Id,
                            Date = today,
                            Time = DateTime.Now.TimeOfDay,
                            Status = "Present"
                        });
                    }
                }
                else
                {
                    bestMatch = null; // Ensure we don't return partial match
                }
                
                results.Add((bestMatch, alreadyMarked, alreadyMarked ? "Already Marked" : "Attendance Marked", maxScore, face));
            }

            return results;
        }
    }
}

```


---

### FaceAttendance.Services\CameraService.cs

```cs

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emgu.CV;
using Emgu.CV.Structure;
using FaceAttendance.Core.Interfaces;

namespace FaceAttendance.Services
{
    public class CameraService : ICameraService
    {
        private VideoCapture? _capture;
        private CancellationTokenSource? _cts;
        private Task? _captureTask;
        private bool _isRunning;

        public event EventHandler<byte[]>? FrameCaptured;

        public bool IsRunning => _isRunning;

        public void StartService()
        {
            if (_isRunning) return;

            try 
            {
                System.IO.File.AppendAllText("camera_debug.log", $"{DateTime.Now}: Starting camera initialization...\n");
                
                _capture = new VideoCapture(0, VideoCapture.API.DShow);
                System.IO.File.AppendAllText("camera_debug.log", $"{DateTime.Now}: DShow IsOpened: {_capture.IsOpened}\n");

                if (!_capture.IsOpened)
                {
                    _capture.Dispose();
                    _capture = new VideoCapture(0, VideoCapture.API.Msmf);
                    System.IO.File.AppendAllText("camera_debug.log", $"{DateTime.Now}: MSMF IsOpened: {_capture.IsOpened}\n");
                }
                if (!_capture.IsOpened)
                {
                    _capture.Dispose();
                    _capture = new VideoCapture(0);
                    System.IO.File.AppendAllText("camera_debug.log", $"{DateTime.Now}: Default IsOpened: {_capture.IsOpened}\n");
                }

                if (!_capture.IsOpened)
                {
                    throw new Exception("Camera could not be opened using DShow, MSMF, or Any API.");
                }

                System.IO.File.AppendAllText("camera_debug.log", $"{DateTime.Now}: Camera successfully opened. Starting capture loop.\n");
                _isRunning = true;
                _cts = new CancellationTokenSource();
                _captureTask = Task.Run(() => CaptureLoop(_cts.Token));
            }
            catch (Exception ex)
            {
                // Handle or log error
                System.IO.File.AppendAllText("camera_debug.log", $"{DateTime.Now}: Exception: {ex.ToString()}\n");
                System.IO.File.WriteAllText("camera_error.log", $"Error starting camera: {ex.ToString()}");
                Console.WriteLine($"Error starting camera: {ex.Message}");
                _isRunning = false;
            }
        }

        public void StopService()
        {
            if (!_isRunning) return;

            _cts?.Cancel();
            // Let the thread die organically to avoid cross-thread deadlocks
            _captureTask = null;
            
            _capture?.Dispose();
            _capture = null;
            _isRunning = false;
        }

        private void CaptureLoop(CancellationToken token)
        {
            using var mat = new Mat();
            
            while (!token.IsCancellationRequested && _capture != null)
            {
                if (_capture.Read(mat) && !mat.IsEmpty)
                {
                    // Convert Mat to byte[] (Bitmap/JPEG) for UI
                    // We use Bitmap to get bytes easily
                    using (var bitmap = mat.ToBitmap())
                    {
                        using (var stream = new MemoryStream())
                        {
                            bitmap.Save(stream, ImageFormat.Bmp); // Bmp is fast, Jpeg is smaller
                            var bytes = stream.ToArray();
                            FrameCaptured?.Invoke(this, bytes);
                        }
                    }
                }
                
                // Cap frame rate slightly to avoid 100% CPU loop
                Thread.Sleep(33); // ~30 FPS
            }
        }
    }
}

```


---

### FaceAttendance.Services\FaceRecognitionService.cs

```cs

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using FaceAttendance.Core.Interfaces;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace FaceAttendance.Services
{
    public class FaceRecognitionService : IFaceRecognitionService, IDisposable
    {
        private InferenceSession? _detSession;
        private InferenceSession? _recSession;
        
        // Config
        private const float DetThreshold = 0.5f;
        private const float NmsThreshold = 0.4f;
        private readonly int[] _detInputSize = new[] { 640, 640 }; // 640x640 is standard for SCRFD

        // Standard 5 landmarks for 112x112 alignment
        private readonly PointF[] _refLandmarks = new[]
        {
            new PointF(38.2946f, 51.6963f),
            new PointF(73.5318f, 51.5014f),
            new PointF(56.0252f, 71.7366f),
            new PointF(41.5493f, 92.3655f),
            new PointF(70.7299f, 92.2041f)
        };

        public FaceRecognitionService()
        {
            try 
            {
                var options = new SessionOptions();
                // options.AppendExecutionProvider_CPU(); 
                
                // Assuming buffalo_l paths relative to executable or explicit
                // Adjust strict paths based on deployment
                string detPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "buffalo_l", "det_10g.onnx");
                string recPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "buffalo_l", "w600k_r50.onnx");

                if (File.Exists(detPath)) _detSession = new InferenceSession(detPath, options);
                if (File.Exists(recPath)) _recSession = new InferenceSession(recPath, options);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading models: {ex.Message}");
            }
        }

        public async Task<List<FaceDetectionResult>> DetectFacesAsync(byte[] imageBytes)
        {
            if (_detSession == null) return new List<FaceDetectionResult>();

            return await Task.Run(() =>
            {
                try 
                {
                    using var ms = new MemoryStream(imageBytes);
                    using var originalImage = new Bitmap(ms);
                    
                    // Preprocess
                    var (tensor, ratio, padX, padY) = PreprocessDetection(originalImage);
                    
                    // Run Inference
                    var inputs = new List<NamedOnnxValue>
                    {
                        NamedOnnxValue.CreateFromTensor(_detSession.InputMetadata.Keys.First(), tensor)
                    };

                    using var results = _detSession.Run(inputs);
                    
                    // SCRFD Post-process (Decoding outputs)
                    // Outputs: typically multiple generic "output" names or specific names like "score_8", "bbox_8" etc.
                    // We need to handle dynamic names or indices.
                    // Usually outputs are sorted by stride: 8, 16, 32
                    // 3 outputs per stride: score (1x1xH/sxW/s), bbox (1x4x...), kps (1x10x...) or similar
                    // Let's implement robust decoding based on output shapes.
                    
                    var detections = DecodeScrfdOutputs(results, ratio);
                    
                    // NMS
                    return Nms(detections);
                }
                catch (Exception ex)
                {
                    System.IO.File.AppendAllText("onnx_debug.log", $"Detection Error: {ex.ToString()}\n");
                    Console.WriteLine($"Detection Error: {ex.Message}");
                    return new List<FaceDetectionResult>();
                }
            });
        }

        public async Task<byte[]> GenerateEmbeddingAsync(byte[] imageBytes, FaceDetectionResult face)
        {
            if (_recSession == null) return Array.Empty<byte>();

            return await Task.Run(() =>
            {
                try 
                {
                    using var ms = new MemoryStream(imageBytes);
                    using var originalImage = new Bitmap(ms);
                    
                    // Align and Crop
                    using var alignedFace = AlignFace(originalImage, face.Landmarks);
                    try { alignedFace.Save("aligned_debug.jpg", ImageFormat.Jpeg); } catch {}
                    
                    // Recognition Preprocess
                    var tensor = PreprocessRecognition(alignedFace);
                    
                    var inputs = new List<NamedOnnxValue>
                    {
                        NamedOnnxValue.CreateFromTensor(_recSession.InputMetadata.Keys.First(), tensor)
                    };

                    using var results = _recSession.Run(inputs);
                    var output = results.First().AsTensor<float>();
                    var embedding = Normalize(output.ToArray());
                    
                    // Initializing byte array
                    var byteEmbedding = new byte[embedding.Length * 4];
                    Buffer.BlockCopy(embedding, 0, byteEmbedding, 0, byteEmbedding.Length);
                    
                    return byteEmbedding;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Recognition Error: {ex.Message}");
                    return Array.Empty<byte>();
                }
            });
        }

        public float CalculateSimilarity(byte[] embedding1, byte[] embedding2)
        {
             if (embedding1.Length == 0 || embedding2.Length == 0) return 0;
            
            var float1 = new float[embedding1.Length / 4];
            var float2 = new float[embedding2.Length / 4];
            
            Buffer.BlockCopy(embedding1, 0, float1, 0, embedding1.Length);
            Buffer.BlockCopy(embedding2, 0, float2, 0, embedding2.Length);
            
            var dot = float1.Zip(float2, (a, b) => a * b).Sum();
            var mag1 = Math.Sqrt(float1.Sum(x => x * x));
            var mag2 = Math.Sqrt(float2.Sum(x => x * x));
            
            return (float)(dot / (mag1 * mag2));
        }

        #region Private Helpers

        private (DenseTensor<float>, float ratio, float padX, float padY) PreprocessDetection(Bitmap image)
        {
            int targetW = _detInputSize[0];
            int targetH = _detInputSize[1];
            
            float ratio = Math.Min((float)targetW / image.Width, (float)targetH / image.Height);
            int newW = (int)(image.Width * ratio);
            int newH = (int)(image.Height * ratio);
            
            using var resized = new Bitmap(targetW, targetH);
            using (var g = Graphics.FromImage(resized))
            {
                g.Clear(Color.Black);
                g.DrawImage(image, 0, 0, newW, newH);
            }

            var tensor = new DenseTensor<float>(new[] { 1, 3, targetH, targetW });
            
            // Bitmap lock bits for speed
            var data = resized.LockBits(new Rectangle(0, 0, targetW, targetH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                int stride = data.Stride;
                
                for (int y = 0; y < targetH; y++)
                {
                    for (int x = 0; x < targetW; x++)
                    {
                        // Normalize 0-255 to usually - mean / std? 
                        // SCRFD usually requires 0-255 input directly or simple mean subtraction?
                        // InsightFace models often take RGB mean 127.5 std 128.0 (normalized -1 to 1) 
                        // OR simple sub mean. Checking config... 
                        // Default InsightFace `det_10g` uses mean 127.5, std 128.0.
                        
                        // BGR to RGB? Bitmap is BGR in memory usually (Format24bppRgb is distinct but verify).
                        // Windows Bitmap is BGR.
                        
                        byte b = ptr[y * stride + x * 3];
                        byte g = ptr[y * stride + x * 3 + 1];
                        byte r = ptr[y * stride + x * 3 + 2];
                        
                        tensor[0, 0, y, x] = (r - 127.5f) / 128.0f;
                        tensor[0, 1, y, x] = (g - 127.5f) / 128.0f;
                        tensor[0, 2, y, x] = (b - 127.5f) / 128.0f;
                    }
                }
            }
            resized.UnlockBits(data);
            
            return (tensor, ratio, 0, 0);
        }

        private List<FaceDetectionResult> DecodeScrfdOutputs(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results, float ratio)
        {
            var detections = new List<FaceDetectionResult>();
            
            // Simplified decoding knowing structure of det_10g (strides 8, 16, 32)
            // Need to map outputs correctly. 
            // In C# OnnxRuntime, we iterate.
            
            // This part is tricky without exact output names.
            // But usually they come in order: score_8, bbox_8, kps_8, score_16...
            // Let's assume order or scan by shape.
            
            var resultList = results.ToList();
            var debugInfo = string.Join("\n", resultList.Select(r => $"{r.Name}: {string.Join(",", r.AsTensor<float>().Dimensions.ToArray())}"));
            System.IO.File.WriteAllText("onnx_debug.log", $"ONNX Outputs:\n{debugInfo}\n");

            int[] strides = { 8, 16, 32 };
            
            for (int i = 0; i < strides.Length; i++)
            {
                int stride = strides[i];
                // Assuming result order: score, bbox, kps for stride 8, then 16, then 32
                // Or checking shapes.
                // Score: 1x1x(H/s)x(W/s) ? NO, SCRFD usually: 1x(H*W*nA)x1
                // Let's implement simplified anchoring using loops if shape assumption fails.
                
                // For robustness, I will just return a placeholder logic if I can't guarantee output format.
                // But to make it work, I must interpret them.
                // Looking at standard buffalo_l export: 9 outputs total.
                // indices: 0=score8, 1=bbox8, 2=kps8, 3=score16... 
                
                var scoreTensor = resultList[i].AsTensor<float>(); // 0, 1, 2 = scores
                var bboxTensor = resultList[i + 3].AsTensor<float>(); // 3, 4, 5 = bboxes
                var kpsTensor = resultList[i + 6].AsTensor<float>(); // 6, 7, 8 = kps
                
                // Process each stride
                int featW = _detInputSize[0] / stride;
                int featH = _detInputSize[1] / stride;
                int numAnchorsPerPixel = scoreTensor.Dimensions[0] / (featW * featH); 
                
                int index = 0;
                for (int y = 0; y < featH; y++)
                {
                    for (int x = 0; x < featW; x++)
                    {
                        for (int a = 0; a < numAnchorsPerPixel; a++)
                        {
                            float score = scoreTensor[index, 0];
                            if (score >= DetThreshold)
                            {
                                float anchorX = x * stride; 
                                float anchorY = y * stride;
                                
                                float l = bboxTensor[index, 0] * stride;
                                float t = bboxTensor[index, 1] * stride;
                                float r = bboxTensor[index, 2] * stride;
                                float b = bboxTensor[index, 3] * stride;
                                
                                float x1 = anchorX - l;
                                float y1 = anchorY - t;
                                float x2 = anchorX + r;
                                float y2 = anchorY + b;
                                
                                var kps = new PointF[5];
                                for (int k = 0; k < 5; k++)
                                {
                                    float kx = kpsTensor[index, k * 2] * stride;
                                    float ky = kpsTensor[index, k * 2 + 1] * stride;
                                    kps[k] = new PointF((anchorX + kx) / ratio, (anchorY + ky) / ratio);
                                }
                                
                                var rect = new Rectangle((int)(x1 / ratio), (int)(y1 / ratio), (int)((x2 - x1) / ratio), (int)((y2 - y1) / ratio));
                                detections.Add(new FaceDetectionResult(rect, kps, score));
                            }
                            index++;
                        }
                    }
                }
            }

            return detections;
        }
        
        private List<FaceDetectionResult> Nms(List<FaceDetectionResult> dets)
        {
            var sorted = dets.OrderByDescending(d => d.Score).ToList();
            var result = new List<FaceDetectionResult>();
            
            while (sorted.Count > 0)
            {
                var current = sorted[0];
                result.Add(current);
                sorted.RemoveAt(0);
                
                sorted.RemoveAll(d => Iou(current.Box, d.Box) > NmsThreshold);
            }
            
            return result;
        }

        private float Iou(Rectangle r1, Rectangle r2)
        {
            Rectangle intersect = Rectangle.Intersect(r1, r2);
            float interArea = intersect.Width * intersect.Height;
            if (intersect.Width < 0 || intersect.Height < 0) interArea = 0;
            
            float unionArea = (r1.Width * r1.Height) + (r2.Width * r2.Height) - interArea;
            return interArea / unionArea;
        }

        private Bitmap AlignFace(Bitmap src, PointF[] landmarks)
        {
            // Use Emgu.CV for warp affine
            // Convert Bitmap to Image<Bgr, byte>
            using var img = src.ToImage<Bgr, byte>();
            
            var srcPts = landmarks;
            var dstPts = _refLandmarks;
            
            // Start Affine Transformation
            // Need 3 points for affine. Use Left Eye, Right Eye, and Nose for better stability.
            PointF[] src3 = { srcPts[0], srcPts[1], srcPts[2] }; 
            PointF[] dst3 = { dstPts[0], dstPts[1], dstPts[2] };
            
            using var transMat = CvInvoke.GetAffineTransform(src3, dst3);
            var aligned = new Image<Bgr, byte>(112, 112);
            CvInvoke.WarpAffine(img, aligned, transMat, new Size(112, 112));
            
            return aligned.ToBitmap();
        }

        private DenseTensor<float> PreprocessRecognition(Bitmap bitmap)
        {
            // ArcFace: 112x112, RGB, (x - 127.5)/128
            var tensor = new DenseTensor<float>(new[] { 1, 3, 112, 112 });
            
            var data = bitmap.LockBits(new Rectangle(0, 0, 112, 112), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                int stride = data.Stride;
                
                for (int y = 0; y < 112; y++)
                {
                    for (int x = 0; x < 112; x++)
                    {
                        byte b = ptr[y * stride + x * 3];
                        byte g = ptr[y * stride + x * 3 + 1];
                        byte r = ptr[y * stride + x * 3 + 2];
                        
                        tensor[0, 0, y, x] = (r - 127.5f) / 128.0f;
                        tensor[0, 1, y, x] = (g - 127.5f) / 128.0f;
                        tensor[0, 2, y, x] = (b - 127.5f) / 128.0f;
                    }
                }
            }
            bitmap.UnlockBits(data);
            return tensor;
        }
        
        private float[] Normalize(float[] v)
        {
            var sum = v.Sum(x => x * x);
            var norm = (float)Math.Sqrt(sum);
            return v.Select(x => x / norm).ToArray();
        }
        
        public void Dispose()
        {
            _detSession?.Dispose();
            _recSession?.Dispose();
        }

        #endregion
    }
}

```


---

### FaceAttendance.UI\ViewModels\AttendanceViewModel.cs

```cs

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Services;

namespace FaceAttendance.UI.ViewModels
{
    public partial class AttendanceViewModel : ObservableObject, IDisposable
    {
        private readonly ICameraService _cameraService;
        private readonly AttendanceService _attendanceService;
        private bool _isProcessing;

        [ObservableProperty]
        private BitmapImage? _cameraFeed;

        [ObservableProperty]
        private string _resultMessage = "Waiting for face...";

        [ObservableProperty]
        private string _lastRecognizedName = "-";

        [ObservableProperty]
        private string _confidenceScore = "-";

        public AttendanceViewModel(ICameraService cameraService, AttendanceService attendanceService)
        {
            _cameraService = cameraService;
            _attendanceService = attendanceService;
            
            _cameraService.FrameCaptured += OnFrameCaptured;
            _cameraService.StartService();
        }

        private void OnFrameCaptured(object? sender, byte[] bytes)
        {
            // First, update the camera feed for smooth video
            // But if we want to draw boxes, we need to process it first or overlay.
            // Overlaying is better for performance (don't draw on every frame if detection is slow).
            // But for simplicity, we draw on the frame we display.
            
            // Running detection every frame is heavy. 
            // Better: Run detection in background, update overlay. 
            // Even simpler for this requirement: Run detection on every frame if fast enough, 
            // or stick to the "Process periodically" model and just draw *last known* boxes?
            // Let's try processing periodically and drawing on that specific frame.
            
            if (_isProcessing) 
            {
                 // Show raw feed if processing
                 UpdateImage(bytes);
                 return;
            }

            _isProcessing = true;
            
            // Run processing in background to prevent UI jitter
            _ = Task.Run(async () =>
            {
                try 
                {
                    // Run detection/recognition
                    var results = await _attendanceService.ProcessFrameAsync(bytes);
                    
                    // Draw boxes if any
                    if (results.Any())
                    {
                        using var ms = new MemoryStream(bytes);
                        using var bitmap = new Bitmap(ms);
                        using var g = Graphics.FromImage(bitmap);
                        var pen = new Pen(Color.LimeGreen, 3);
                        var font = new Font("Arial", 16);
                        var brush = Brushes.LimeGreen;

                        foreach (var (student, alreadyMarked, sessionStatus, confidence, face) in results)
                        {
                            g.DrawRectangle(pen, face.Box);
                            
                            string name = student?.Name ?? "Unknown";
                            string info = $"{name} ({confidence:P0})";
                            if (alreadyMarked) info += " [Marked]";
                            
                            // Draw header background
                            var size = g.MeasureString(info, font);
                            g.FillRectangle(Brushes.Black, face.Box.X, face.Box.Y - size.Height, size.Width, size.Height);
                            g.DrawString(info, font, brush, face.Box.X, face.Box.Y - size.Height);

                            // Update ViewModel properties for side panel (just show first match)
                            if (student != null)
                            {
                               _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => 
                               {
                                   LastRecognizedName = student.Name;
                                   ConfidenceScore = confidence.ToString("P1");
                                   ResultMessage = sessionStatus;
                               });
                            }
                        }

                        // Save drawn bitmap to bytes for display
                        using var outStream = new MemoryStream();
                        bitmap.Save(outStream, ImageFormat.Bmp);
                        UpdateImage(outStream.ToArray());
                    }
                    else
                    {
                        UpdateImage(bytes);
                         _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => 
                         {
                             ResultMessage = "Scanning...";
                         });
                    }
                }
                catch (Exception ex)
                {
                    // Log error
                    System.Diagnostics.Debug.WriteLine(ex.Message);
                     UpdateImage(bytes);
                }
                finally
                {
                    _isProcessing = false;
                }
            });
        }
        
        private void UpdateImage(byte[] bytes)
        {
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                using var stream = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                CameraFeed = image;
            });
        }
        
        public void Dispose()
        {
            _cameraService.FrameCaptured -= OnFrameCaptured;
            _cameraService.StopService();
        }
    }
}

```


---

### FaceAttendance.UI\ViewModels\DashboardViewModel.cs

```cs

using CommunityToolkit.Mvvm.ComponentModel;
using FaceAttendance.Core.Interfaces;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using FaceAttendance.Core.Models;

namespace FaceAttendance.UI.ViewModels
{
    public partial class DashboardViewModel : ObservableObject
    {
        private readonly IAttendanceRepository _repository;

        [ObservableProperty]
        private int _totalStudents;

        [ObservableProperty]
        private int _presentToday;

        public ObservableCollection<AttendanceRecord> RecentActivity { get; } = new();

        public DashboardViewModel(IAttendanceRepository repository)
        {
            _repository = repository;
            LoadStatsAsync();
        }

        private async void LoadStatsAsync()
        {
            // Simple stats
            var students = await _repository.GetAllStudentsAsync();
            TotalStudents = System.Linq.Enumerable.Count(students);
            
            var todayRecords = await _repository.GetAttendanceRecordsAsync(System.DateTime.Today);
            PresentToday = System.Linq.Enumerable.Count(todayRecords);
            
            // Populate Recent Activity
            RecentActivity.Clear();
            foreach (var record in todayRecords)
            {
                RecentActivity.Add(record);
            }
        }
    }
}

```


---

### FaceAttendance.UI\ViewModels\MainViewModel.cs

```cs

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using System;

namespace FaceAttendance.UI.ViewModels
{
    public partial class MainViewModel : ObservableObject
    {
        private readonly IServiceProvider _serviceProvider;

        [ObservableProperty]
        private object? _currentViewModel;

        public MainViewModel(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
            // Default to Dashboard
            NavigateToDashboard();
        }

        private void ChangeViewModel<TViewModel>() where TViewModel : class
        {
            // Do not switch if already on the requested view
            if (CurrentViewModel is TViewModel) return;

            // Dispose the current view model first, so it releases resources (like CameraService)
            if (CurrentViewModel is IDisposable disposable)
            {
                disposable.Dispose();
            }

            // Now resolve and set the new view model, which can safely acquire resources
            CurrentViewModel = _serviceProvider.GetRequiredService<TViewModel>();
        }

        [RelayCommand]
        public void NavigateToDashboard() => ChangeViewModel<DashboardViewModel>();

        [RelayCommand]
        public void NavigateToRegister() => ChangeViewModel<RegisterViewModel>();

        [RelayCommand]
        public void NavigateToAttendance() => ChangeViewModel<AttendanceViewModel>();
    }
}

```


---

### FaceAttendance.UI\ViewModels\RegisterViewModel.cs

```cs

using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Services;

namespace FaceAttendance.UI.ViewModels
{
    public partial class RegisterViewModel : ObservableObject, IDisposable
    {
        private readonly ICameraService _cameraService;
        private readonly AttendanceService _attendanceService;
        private readonly IFaceRecognitionService _recognitionService;

        private bool _isCapturing;

        [ObservableProperty]
        private string _studentName = string.Empty;

        [ObservableProperty]
        private string _studentId = string.Empty;

        [ObservableProperty]
        private string _course = string.Empty;

        [ObservableProperty]
        private string _year = string.Empty;

        [ObservableProperty]
        private string _semester = string.Empty;

        [ObservableProperty]
        private string _group = string.Empty;

        [ObservableProperty]
        private BitmapImage? _cameraFeed;

        [ObservableProperty]
        private string _statusMessage = string.Empty;

        private byte[]? _currentFrame;

        public RegisterViewModel(ICameraService cameraService, AttendanceService attendanceService, IFaceRecognitionService recognitionService)
        {
            _cameraService = cameraService;
            _attendanceService = attendanceService;
            _recognitionService = recognitionService;
            
            _cameraService.FrameCaptured += OnFrameCaptured;
            _cameraService.StartService();
        }

        private void OnFrameCaptured(object? sender, byte[] bytes)
        {
            _currentFrame = bytes;
            
            // Update UI on UI thread non-blockingly
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                using var stream = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                CameraFeed = image;
            });
        }

        [RelayCommand]
        public async Task CaptureAndRegister()
        {
            if (_currentFrame == null) 
            {
                StatusMessage = "No camera feed.";
                return;
            }

            if (string.IsNullOrWhiteSpace(StudentName) || string.IsNullOrWhiteSpace(StudentId))
            {
                StatusMessage = "Name and ID required.";
                return;
            }
            if (string.IsNullOrWhiteSpace(Course) || string.IsNullOrWhiteSpace(Year) || string.IsNullOrWhiteSpace(Semester) || string.IsNullOrWhiteSpace(Group))
            {
                StatusMessage = "Course, Year, Semester, and Group are required.";
                return;
            }

            if (_isCapturing) return;
            _isCapturing = true;

            try 
            {
                StatusMessage = "Analyzing face stability... Please hold still.";
                
                // Stability Check Loop
                bool isStable = false;
                System.Drawing.Rectangle lastBox = System.Drawing.Rectangle.Empty;
                int stableFramesCount = 0;
                
                // Wait for up to 5 seconds to get 3 consecutive stable frames
                var timeoutTask = Task.Delay(5000);
                
                await Task.Run(async () =>
                {
                    while (!isStable && !timeoutTask.IsCompleted)
                    {
                        var frame = _currentFrame;
                        if (frame == null) { await Task.Delay(100); continue; }

                        var detections = await _recognitionService.DetectFacesAsync(frame);
                        if (detections.Count == 1 && detections[0].Score > 0.6)
                        {
                            var box = detections[0].Box;
                            if (lastBox != System.Drawing.Rectangle.Empty)
                            {
                                // Check if box center moved significantly (> 5% of width)
                                float dx = Math.Abs(box.X - lastBox.X);
                                float dy = Math.Abs(box.Y - lastBox.Y);
                                
                                if (dx < box.Width * 0.05f && dy < box.Height * 0.05f)
                                {
                                    stableFramesCount++;
                                    if (stableFramesCount >= 3)
                                    {
                                        isStable = true;
                                    }
                                }
                                else
                                {
                                    stableFramesCount = 0; // reset
                                    _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => StatusMessage = "Movement detected. Please hold still...");
                                }
                            }
                            lastBox = box;
                        }
                        else
                        {
                            stableFramesCount = 0;
                            lastBox = System.Drawing.Rectangle.Empty;
                            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => StatusMessage = "Looking for a single clear face...");
                        }
                        await Task.Delay(150); // Frame sampling delay
                    }
                    
                    if (isStable)
                    {
                        _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => StatusMessage = "Capturing...");
                        await _attendanceService.RegisterStudentAsync(StudentName, StudentId, Course, Year, Semester, Group, _currentFrame!);
                    }
                });

                if (isStable)
                {
                    StatusMessage = $"Registered {StudentName} successfully!";
                    StudentName = "";
                    StudentId = "";
                    Course = "";
                    Year = "";
                    Semester = "";
                    Group = "";
                }
                else
                {
                    StatusMessage = "Registration failed. Could not capture a stable face. Try again.";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                _isCapturing = false;
            }
        }
        
        public void Dispose()
        {
             _cameraService.FrameCaptured -= OnFrameCaptured;
             _cameraService.StopService();
        }
    }
}

```


---

### FaceAttendance.UI\Views\AttendanceView.xaml

```xaml

<UserControl x:Class="FaceAttendance.UI.Views.AttendanceView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" 
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008" 
             mc:Ignorable="d" 
             d:DesignHeight="450" d:DesignWidth="800">
    <Grid>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="2*"/>
            <ColumnDefinition Width="1*"/>
        </Grid.ColumnDefinitions>

        <!-- Camera Feed -->
        <Border BorderBrush="Gray" BorderThickness="1" Margin="0,0,10,0">
            <StackPanel VerticalAlignment="Center">
                 <Image Source="{Binding CameraFeed}" Stretch="Uniform" Height="400"/>
                 <TextBlock Text="Scanning..." HorizontalAlignment="Center" Margin="5"/>
            </StackPanel>
        </Border>

        <!-- Recognition Result -->
        <StackPanel Grid.Column="1" Margin="10">
            <TextBlock Text="Attendance Mode" FontSize="20" FontWeight="Bold" Margin="0,0,0,20"/>

            <Border Background="#F0F3F4" Padding="15" CornerRadius="5">
                <StackPanel>
                    <TextBlock Text="Identified:" Foreground="Gray"/>
                    <TextBlock Text="{Binding LastRecognizedName}" FontSize="24" FontWeight="Bold" Margin="0,0,0,10"/>
                    
                    <TextBlock Text="Confidence:" Foreground="Gray"/>
                    <TextBlock Text="{Binding ConfidenceScore}" FontSize="16" Margin="0,0,0,10"/>

                    <TextBlock Text="Status:" Foreground="Gray"/>
                    <TextBlock Text="{Binding ResultMessage}" FontSize="16" Foreground="#2ECC71" TextWrapping="Wrap"/>
                </StackPanel>
            </Border>
        </StackPanel>
    </Grid>
</UserControl>

```


---

### FaceAttendance.UI\Views\AttendanceView.xaml.cs

```cs

using System.Windows.Controls;

namespace FaceAttendance.UI.Views
{
    public partial class AttendanceView : UserControl
    {
        public AttendanceView()
        {
            InitializeComponent();
        }
    }
}

```


---

### FaceAttendance.UI\Views\DashboardView.xaml

```xaml

<UserControl x:Class="FaceAttendance.UI.Views.DashboardView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" 
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008" 
             mc:Ignorable="d" 
             d:DesignHeight="450" d:DesignWidth="800">
    <Grid>
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
        </Grid.RowDefinitions>

        <TextBlock Text="Dashboard" FontSize="24" FontWeight="Bold" Margin="0,0,0,20"/>

        <StackPanel Grid.Row="1">
            <!-- Stats Cards -->
            <StackPanel Orientation="Horizontal" Margin="0,0,0,20">
                <Border Background="#3498DB" Padding="20" CornerRadius="5" Margin="0,0,10,0" Width="200">
                    <StackPanel>
                        <TextBlock Text="Total Students" Foreground="White"/>
                        <!-- Bind to a property in VM if available, currently I didn't verify TotalStudents property exposure -->
                        <TextBlock Text="{Binding TotalStudents}" Foreground="White" FontSize="24" FontWeight="Bold"/>
                    </StackPanel>
                </Border>
                <Border Background="#2ECC71" Padding="20" CornerRadius="5" Margin="0,0,10,0" Width="200">
                    <StackPanel>
                        <TextBlock Text="Present Today" Foreground="White"/>
                        <TextBlock Text="{Binding PresentToday}" Foreground="White" FontSize="24" FontWeight="Bold"/>
                    </StackPanel>
                </Border>
            </StackPanel>

            <TextBlock Text="Recent Activity" FontSize="18" FontWeight="SemiBold" Margin="0,0,0,10"/>
            <DataGrid ItemsSource="{Binding RecentActivity}" AutoGenerateColumns="False" CanUserAddRows="False" IsReadOnly="True">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="Name" Binding="{Binding StudentName}" Width="*"/>
                    <DataGridTextColumn Header="ID" Binding="{Binding StudentId}" Width="100"/>
                    <DataGridTextColumn Header="Date" Binding="{Binding Date, StringFormat={}{0:yyyy-MM-dd}}" Width="100"/>
                    <DataGridTextColumn Header="Time" Binding="{Binding Time, StringFormat=hh\\:mm}" Width="100"/>
                    <DataGridTextColumn Header="Status" Binding="{Binding Status}" Width="100"/>
                </DataGrid.Columns>
            </DataGrid>
        </StackPanel>
    </Grid>
</UserControl>

```


---

### FaceAttendance.UI\Views\DashboardView.xaml.cs

```cs

using System.Windows.Controls;

namespace FaceAttendance.UI.Views
{
    public partial class DashboardView : UserControl
    {
        public DashboardView()
        {
            InitializeComponent();
        }
    }
}

```


---

### FaceAttendance.UI\Views\RegisterView.xaml

```xaml

<UserControl x:Class="FaceAttendance.UI.Views.RegisterView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" 
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008" 
             mc:Ignorable="d" 
             d:DesignHeight="450" d:DesignWidth="800">
    <Grid>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="2*"/>
            <ColumnDefinition Width="1*"/>
        </Grid.ColumnDefinitions>

        <!-- Camera Feed -->
        <Border BorderBrush="Gray" BorderThickness="1" Margin="0,0,10,0">
            <StackPanel VerticalAlignment="Center">
                 <!-- Image control for camera feed -->
                 <Image Source="{Binding CameraFeed}" Stretch="Uniform" Height="400"/>
                 <TextBlock Text="Camera Feed" HorizontalAlignment="Center" Margin="5"/>
            </StackPanel>
        </Border>

        <!-- Form -->
        <StackPanel Grid.Column="1" Margin="10">
            <TextBlock Text="Register New Student" FontSize="20" FontWeight="Bold" Margin="0,0,0,20"/>

            <TextBlock Text="Full Name"/>
            <TextBox Text="{Binding StudentName, UpdateSourceTrigger=PropertyChanged}" Margin="0,5,0,10" Padding="5"/>

            <TextBlock Text="Student ID"/>
            <TextBox Text="{Binding StudentId, UpdateSourceTrigger=PropertyChanged}" Margin="0,5,0,10" Padding="5"/>

            <TextBlock Text="Course (e.g. CSE)"/>
            <TextBox Text="{Binding Course, UpdateSourceTrigger=PropertyChanged}" Margin="0,5,0,10" Padding="5"/>

            <TextBlock Text="Year"/>
            <TextBox Text="{Binding Year, UpdateSourceTrigger=PropertyChanged}" Margin="0,5,0,10" Padding="5"/>

            <TextBlock Text="Semester"/>
            <TextBox Text="{Binding Semester, UpdateSourceTrigger=PropertyChanged}" Margin="0,5,0,10" Padding="5"/>

            <TextBlock Text="Group (e.g. Regular)"/>
            <TextBox Text="{Binding Group, UpdateSourceTrigger=PropertyChanged}" Margin="0,5,0,10" Padding="5"/>

            <Button Content="Capture &amp; Register" Command="{Binding CaptureAndRegisterCommand}" Padding="10" Margin="0,20,0,10" Background="#3498DB" Foreground="White" FontWeight="Bold"/>

            <TextBlock Text="{Binding StatusMessage}" Foreground="Red" TextWrapping="Wrap" FontSize="14"/>
        </StackPanel>
    </Grid>
</UserControl>

```


---

### FaceAttendance.UI\Views\RegisterView.xaml.cs

```cs

using System.Windows.Controls;

namespace FaceAttendance.UI.Views
{
    public partial class RegisterView : UserControl
    {
        public RegisterView()
        {
            InitializeComponent();
        }
    }
}

```


---

### FaceAttendance.UI\App.xaml

```xaml

<Application x:Class="FaceAttendance.UI.App"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Startup="OnStartup">
    <Application.Resources>
    </Application.Resources>
</Application>

```


---

### FaceAttendance.UI\App.xaml.cs

```cs

using System;
using System.Windows;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Data.Repositories;
using FaceAttendance.Services;
using FaceAttendance.UI.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FaceAttendance.UI
{
    public partial class App : Application
    {
        public new static App Current => (App)Application.Current;
        public IServiceProvider Services { get; }

        public App()
        {
            this.DispatcherUnhandledException += (s, e) =>
            {
                System.IO.File.WriteAllText("crash.log", e.Exception.ToString());
                MessageBox.Show(e.Exception.ToString(), "Application Error", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
                Shutdown();
            };

            try
            {
                Services = ConfigureServices();
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText("crash.log", ex.ToString());
                MessageBox.Show(ex.ToString(), "Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(1);
            }
        }

        private static IServiceProvider ConfigureServices()
        {
            var services = new ServiceCollection();

            // Configuration
            var builder = new ConfigurationBuilder()
                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

            IConfiguration configuration = builder.Build();
            services.AddSingleton(configuration);

            // Services
            services.AddSingleton<IAttendanceRepository, AttendanceRepository>();
            services.AddSingleton<ICameraService, CameraService>();
            services.AddSingleton<IFaceRecognitionService, FaceRecognitionService>();
            services.AddSingleton<AttendanceService>();

            // ViewModels
            services.AddTransient<MainViewModel>();
            services.AddTransient<DashboardViewModel>();
            services.AddTransient<RegisterViewModel>();
            services.AddTransient<AttendanceViewModel>();

            // Views
            services.AddSingleton<MainWindow>();

            return services.BuildServiceProvider();
        }

        private void OnStartup(object sender, StartupEventArgs e)
        {
            var mainWindow = Services.GetRequiredService<MainWindow>();
            mainWindow.Show();
        }
    }
}

```


---

### FaceAttendance.UI\MainWindow.xaml

```xaml

<Window x:Class="FaceAttendance.UI.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
        xmlns:vm="clr-namespace:FaceAttendance.UI.ViewModels"
        xmlns:views="clr-namespace:FaceAttendance.UI.Views"
        mc:Ignorable="d"
        Title="Face Attendance System" Height="600" Width="900"
        WindowStartupLocation="CenterScreen">
    
    <Window.Resources>
        <DataTemplate DataType="{x:Type vm:DashboardViewModel}">
            <views:DashboardView />
        </DataTemplate>
        <DataTemplate DataType="{x:Type vm:RegisterViewModel}">
            <views:RegisterView />
        </DataTemplate>
        <DataTemplate DataType="{x:Type vm:AttendanceViewModel}">
            <views:AttendanceView />
        </DataTemplate>
    </Window.Resources>

    <Grid>
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
        </Grid.RowDefinitions>

        <!-- Navigation Bar -->
        <Border Background="#2C3E50" Padding="10">
            <StackPanel Orientation="Horizontal">
                <TextBlock Text="Face Attendance" Foreground="White" FontSize="20" FontWeight="Bold" VerticalAlignment="Center" Margin="0,0,20,0"/>
                
                <Button Content="Dashboard" Command="{Binding NavigateToDashboardCommand}" Padding="10,5" Margin="5"/>
                <Button Content="Register Student" Command="{Binding NavigateToRegisterCommand}" Padding="10,5" Margin="5"/>
                <Button Content="Take Attendance" Command="{Binding NavigateToAttendanceCommand}" Padding="10,5" Margin="5"/>
            </StackPanel>
        </Border>

        <!-- Main Content -->
        <ContentControl Grid.Row="1" Content="{Binding CurrentViewModel}" Margin="10"/>
    </Grid>
</Window>

```


---

### FaceAttendance.UI\MainWindow.xaml.cs

```cs

using System.Windows;
using FaceAttendance.UI.ViewModels;

namespace FaceAttendance.UI
{
    public partial class MainWindow : Window
    {
        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}

```
