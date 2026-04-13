## Top 4 Most Important Files

Generated on 04/11/2026 13:43:03

This selection covers the AI logic, business coordination, database persistence, and UI integration.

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

