# Facial Recognition Attendance System - Full Source Code Summary

This document contains the core logic, models, and web components for the Facial Recognition Attendance System.

---

## 1. Core Logic & Shared Models

### Student.cs
`FaceAttendance.Core/Models/Student.cs`
```csharp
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

### AttendanceService.cs
`FaceAttendance.Services/AttendanceService.cs`
```csharp
using System;
using System.Collections.Generic;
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

        public async Task<List<(Student? Student, bool AlreadyMarked, string SessionStatus, float Confidence, FaceDetectionResult Face)>> ProcessFrameAsync(byte[] frameBytes)
        {
            if (_cachedStudents.Count == 0) await RefreshStudentCacheAsync();
            var results = new List<(Student?, bool, string, float, FaceDetectionResult)>();
            
            var detections = await _recognitionService.DetectFacesAsync(frameBytes);
            foreach (var face in detections)
            {
                if (face.Score < 0.5) continue;
                var embedding = await _recognitionService.GenerateEmbeddingAsync(frameBytes, face);
                
                Student? bestMatch = null;
                float maxScore = 0;
                const float Threshold = 0.25f;

                foreach (var student in _cachedStudents)
                {
                    if (student.FaceEmbedding == null) continue;
                    var score = _recognitionService.CalculateSimilarity(embedding, student.FaceEmbedding);
                    if (score > maxScore) { maxScore = score; bestMatch = student; }
                }

                if (bestMatch != null && maxScore > Threshold)
                {
                    var today = DateTime.Today;
                    bool alreadyMarked = await _repository.HasAttendanceForDateAsync(bestMatch.Id, today);
                    if (!alreadyMarked)
                    {
                        await _repository.MarkAttendanceAsync(new AttendanceRecord { UserId = bestMatch.Id, Date = today, Status = "Present" });
                    }
                    results.Add((bestMatch, alreadyMarked, "Attendance Recorded", maxScore, face));
                }
            }
            return results;
        }
    }
}
```

### CameraService.cs (Hardware Integration)
`FaceAttendance.Services/CameraService.cs`
```csharp
using System;
using Emgu.CV;
using FaceAttendance.Core.Interfaces;

namespace FaceAttendance.Services
{
    public class CameraService : ICameraService
    {
        private VideoCapture? _capture;
        private bool _isRunning;
        public event EventHandler<byte[]>? FrameCaptured;

        public void StartService()
        {
            _capture = new VideoCapture(0, VideoCapture.API.DShow);
            if (!_capture.IsOpened) _capture = new VideoCapture(0);
            
            _isRunning = true;
            Task.Run(() => {
                using var mat = new Mat();
                while (_isRunning && _capture != null) {
                    if (_capture.Read(mat) && !mat.IsEmpty) {
                        using var bmp = mat.ToBitmap();
                        using var ms = new MemoryStream();
                        bmp.Save(ms, ImageFormat.Bmp);
                        FrameCaptured?.Invoke(this, ms.ToArray());
                    }
                    Thread.Sleep(33); // 30 FPS
                }
            });
        }
    }
}
```

---

## 2. Desktop Application (UI)

### AttendanceViewModel.cs
`FaceAttendance.UI/ViewModels/AttendanceViewModel.cs`
```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using FaceAttendance.Services;

namespace FaceAttendance.UI.ViewModels
{
    public partial class AttendanceViewModel : ObservableObject
    {
        private readonly AttendanceService _attendanceService;
        [ObservableProperty] private BitmapImage? _cameraFeed;
        [ObservableProperty] private string _resultMessage = "Scanning...";

        private void OnFrameCaptured(object? sender, byte[] bytes)
        {
            _ = Task.Run(async () => {
                var results = await _attendanceService.ProcessFrameAsync(bytes);
                // Update UI with detection boxes and matched names...
            });
        }
    }
}
```

---

## 3. Web Administration (ASP.NET Core)

### Program.cs (Web Config)
`FaceAttendance.AdminWeb/Program.cs`
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllersWithViews();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o => o.LoginPath = "/Account/Login");

builder.Services.AddSingleton<IAttendanceRepository, AttendanceRepository>();

var app = builder.Build();
app.UseStaticFiles();

// Mapping the desktop image thumbnails folder to the web app
var imgPath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "FaceAttendance.UI", "img"));
if (Directory.Exists(imgPath)) {
    app.UseStaticFiles(new StaticFileOptions {
        FileProvider = new PhysicalFileProvider(imgPath),
        RequestPath = "/img"
    });
}

app.UseAuthentication();
app.UseAuthorization();
app.MapControllerRoute(name: "default", pattern: "{controller=Admin}/{action=Students}/{id?}");
app.Run();
```

### AdminController.cs
`FaceAttendance.AdminWeb/Controllers/AdminController.cs`
```csharp
[Authorize(Roles = "Admin")]
public class AdminController : Controller
{
    private readonly IAttendanceRepository _repository;

    public async Task<IActionResult> Students(string filter)
    {
        var students = await _repository.GetAllStudentsAsync();
        // Filtering logic...
        return View(students);
    }

    public async Task<IActionResult> Attendance(DateTime? dateFilter)
    {
        var records = await _repository.GetAttendanceRecordsAsync(dateFilter);
        return View(records);
    }

    [HttpPost]
    public async Task<IActionResult> DeleteStudent(int id)
    {
        await _repository.DeleteStudentAsync(id);
        return RedirectToAction(nameof(Students));
    }
}
```

### Attendance.cshtml (Web View)
`FaceAttendance.AdminWeb/Views/Admin/Attendance.cshtml`
```html
@model IEnumerable<FaceAttendance.Core.Models.AttendanceRecord>

<div class="container">
    <h2>Attendance Logs</h2>
    <table class="table table-striped">
        <thead>
            <tr>
                <th>Date</th><th>Student Name</th><th>Student ID</th><th>Status</th>
            </tr>
        </thead>
        <tbody>
            @foreach (var record in Model) {
                <tr>
                    <td>@record.Date.ToShortDateString() @record.Time</td>
                    <td>@record.StudentName</td>
                    <td>@record.StudentId</td>
                    <td><span class="badge bg-success">@record.Status</span></td>
                </tr>
            }
        </tbody>
    </table>
</div>
```

---

## 4. Database Layer (Dapper)

### AttendanceRepository.cs
`FaceAttendance.Data/Repositories/AttendanceRepository.cs`
```csharp
public class AttendanceRepository : IAttendanceRepository
{
    private readonly string _connectionString;

    public async Task MarkAttendanceAsync(AttendanceRecord record)
    {
        const string sql = "INSERT INTO attendance (user_id, date, time, status) VALUES (@UserId, @Date, @Time, @Status);";
        using var conn = new NpgsqlConnection(_connectionString);
        await conn.ExecuteAsync(sql, record);
    }

    public async Task<IEnumerable<Student>> GetAllStudentsAsync()
    {
        const string sql = "SELECT * FROM users;";
        using var conn = new NpgsqlConnection(_connectionString);
        return await conn.QueryAsync<Student>(sql);
    }
}
```
