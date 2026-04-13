using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FaceAttendance.Core.Interfaces;
using FaceAttendance.Core.Models;
using FaceAttendance.Services;

namespace FaceAttendance.UI.ViewModels
{
    public enum TerminalState
    {
        Scanning,
        Confirmed,
        AlreadyMarked,
        NoSession,
        UnknownFace,
        PersistentRecognition
    }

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
        private bool _isAttendanceMarked;

        [ObservableProperty]
        private string _markedStudentName = "";

        [ObservableProperty]
        private string _statusTitle = "";

        [ObservableProperty]
        private string _statusMessage = "";

        [ObservableProperty]
        private TerminalState _currentState = TerminalState.Scanning;

        [ObservableProperty]
        private string _currentTime = "";
        
        // Manual Override Properties
        [ObservableProperty]
        private bool _isManualOverrideOpen;

        [ObservableProperty]
        private string _searchText = "";
        
        public ObservableCollection<Student> AllStudents { get; } = new();
        public ICollectionView FilteredStudents { get; }

        private int _lastIdentifiedUserId = -1;
        private DateTime _lastInteractionTime;

        public AttendanceViewModel(ICameraService cameraService, AttendanceService attendanceService)
        {
            _cameraService = cameraService;
            _attendanceService = attendanceService;
            
            FilteredStudents = CollectionViewSource.GetDefaultView(AllStudents);
            FilteredStudents.Filter = FilterStudents;
            
            _cameraService.FrameCaptured += OnFrameCaptured;
            _cameraService.StartService();
        }

        partial void OnSearchTextChanged(string value)
        {
            FilteredStudents.Refresh();
        }

        private bool FilterStudents(object obj)
        {
            if (obj is Student student)
            {
                if (string.IsNullOrWhiteSpace(SearchText))
                    return true;
                
                return student.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase) || 
                       (!string.IsNullOrEmpty(student.StudentId) && student.StudentId.Contains(SearchText, StringComparison.OrdinalIgnoreCase));
            }
            return false;
        }

        [RelayCommand]
        private void OpenManualOverride()
        {
            // Populate the list from cached students if empty
            if (AllStudents.Count == 0)
            {
                foreach(var s in _attendanceService.GetAllCachedStudents())
                {
                    AllStudents.Add(s);
                }
            }
            SearchText = "";
            IsManualOverrideOpen = true;
        }

        [RelayCommand]
        private async Task MarkManualAttendanceAsync(Student student)
        {
            if (student == null) return;
            
            IsManualOverrideOpen = false;
            
            var (success, message) = await _attendanceService.ManualMarkAttendanceAsync(student.Id);
            
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () => 
            {
                MarkedStudentName = student.Name;
                LastRecognizedName = student.Name;
                
                if (message == "Attendance Marked")
                {
                    StatusTitle = "ATTENDANCE MARKED (MANUAL)";
                    StatusMessage = "";
                    CurrentState = TerminalState.Confirmed;
                }
                else if (message == "Already Marked")
                {
                    StatusTitle = "ALREADY RECORDED";
                    StatusMessage = "Your attendance has already been marked for today.";
                    CurrentState = TerminalState.AlreadyMarked;
                }
                else 
                {
                    StatusTitle = "NO ACTIVE SESSION";
                    StatusMessage = "There is no active session for this student right now.";
                    CurrentState = TerminalState.NoSession;
                }
                
                _lastIdentifiedUserId = student.Id;
                _lastInteractionTime = DateTime.Now;

                await Task.Delay(4000);
                if (CurrentState == TerminalState.Confirmed || CurrentState == TerminalState.AlreadyMarked || CurrentState == TerminalState.NoSession)
                {
                    CurrentState = TerminalState.PersistentRecognition;
                }
            });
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
            
            if (_isProcessing || IsAttendanceMarked) 
            {
                 // Show raw feed if processing, or keep current frozen frame if marked
                 if (!IsAttendanceMarked) UpdateImage(bytes);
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
                                bool isNewPerson = student.Id != _lastIdentifiedUserId;
                                
                                // Re-trigger logic: if same person but 5 seconds have passed, allow re-triggering animation if we weren't already showing them
                                if (!isNewPerson && (DateTime.Now - _lastInteractionTime).TotalSeconds > 5 && CurrentState == TerminalState.PersistentRecognition)
                                {
                                    isNewPerson = true;
                                }

                                if (isNewPerson)
                                {
                                    _lastIdentifiedUserId = student.Id;
                                    _lastInteractionTime = DateTime.Now;
                                }

                                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () => 
                                {
                                    LastRecognizedName = student.Name;
                                    CurrentTime = DateTime.Now.ToString("HH:mm:ss");

                                    if (isNewPerson)
                                    {
                                        MarkedStudentName = student.Name;
                                        
                                        if (sessionStatus == "Attendance Marked")
                                        {
                                            StatusTitle = "ATTENDANCE MARKED";
                                            StatusMessage = "";
                                            CurrentState = TerminalState.Confirmed;
                                            
                                            // Confirmed (Success) animation takes 4 seconds then goes to Persistent
                                            await Task.Delay(4000);
                                            if (CurrentState == TerminalState.Confirmed)
                                            {
                                                CurrentState = TerminalState.PersistentRecognition;
                                            }
                                        }
                                        else if (alreadyMarked)
                                        {
                                            StatusTitle = "ALREADY RECORDED";
                                            StatusMessage = "Your attendance has already been marked for today.";
                                            CurrentState = TerminalState.AlreadyMarked;
                                            // STAY in AlreadyMarked as long as face is there (no auto-fading to Persistent)
                                        }
                                        else if (sessionStatus == "No Active Session")
                                        {
                                            StatusTitle = "NO ACTIVE SESSION";
                                            StatusMessage = "You do not have an active class session right now.";
                                            CurrentState = TerminalState.NoSession;
                                            // STAY in NoSession as long as face is there
                                        }
                                    }
                                    else
                                    {
                                        // If they were already in a persistent feedback state, keep it there
                                        if (CurrentState != TerminalState.Confirmed && 
                                            CurrentState != TerminalState.AlreadyMarked && 
                                            CurrentState != TerminalState.NoSession &&
                                            CurrentState != TerminalState.UnknownFace)
                                        {
                                            CurrentState = TerminalState.PersistentRecognition;
                                        }
                                    }
                                });
                             }
                             else
                             {
                                // Face detected but student is null (Unknown)
                                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => 
                                {
                                    if (CurrentState != TerminalState.Confirmed) // Don't interrupt a success message
                                    {
                                        StatusTitle = "UNKNOWN FACE";
                                        StatusMessage = "We couldn't identify you. Please ensure your face is well-lit.";
                                        LastRecognizedName = "Unknown";
                                        CurrentState = TerminalState.UnknownFace;
                                    }
                                });
                             }
                        }

                        // Save drawn bitmap to bytes for display
                        UpdateImage(bytes);
                    }
                    else
                    {
                        // No face detected
                        if (_lastIdentifiedUserId != -1)
                        {
                            _lastIdentifiedUserId = -1;
                             _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () => 
                             {
                                 // Subtle delay before resetting to avoid flicker on blink
                                 await Task.Delay(500);
                                 if (_lastIdentifiedUserId == -1)
                                 {
                                     CurrentState = TerminalState.Scanning;
                                     StatusTitle = "SYSTEM READY";
                                     StatusMessage = "Please step into the camera range.";
                                     LastRecognizedName = "-";
                                 }
                             });
                        }
                        else if (CurrentState == TerminalState.Scanning && string.IsNullOrEmpty(StatusTitle))
                        {
                             _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => 
                             {
                                 StatusTitle = "SYSTEM READY";
                                 StatusMessage = "Please step into the camera range.";
                             });
                        }
                        
                        UpdateImage(bytes);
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
