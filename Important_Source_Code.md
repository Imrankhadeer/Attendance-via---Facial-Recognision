## Important Source Code Selection

Curated on 04/11/2026 13:23:09

This file contains the core logic and UI components for the system.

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
                    
                    var (tensor, ratio, padX, padY) = PreprocessDetection(originalImage);
                    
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


```xml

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


### FaceAttendance.UI\Views\RegisterView.xaml


```xml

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

