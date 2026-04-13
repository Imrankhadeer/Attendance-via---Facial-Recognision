using CommunityToolkit.Mvvm.ComponentModel;
using FaceAttendance.Core.Interfaces;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using FaceAttendance.Core.Models;
using System.ComponentModel;
using System.Windows.Data;
using System;

namespace FaceAttendance.UI.ViewModels
{
    public partial class DashboardViewModel : ObservableObject
    {
        private readonly IAttendanceRepository _repository;
        private ICollectionView _activityView;

        [ObservableProperty]
        private int _totalStudents;

        [ObservableProperty]
        private int _presentToday;

        [ObservableProperty]
        private string _searchText = string.Empty;

        public ObservableCollection<AttendanceRecord> RecentActivity { get; } = new();

        public DashboardViewModel(IAttendanceRepository repository)
        {
            _repository = repository;
            _activityView = CollectionViewSource.GetDefaultView(RecentActivity);
            _activityView.Filter = FilterActivity;
            
            LoadStatsAsync();
        }

        partial void OnSearchTextChanged(string value)
        {
            _activityView.Refresh();
        }

        private bool FilterActivity(object obj)
        {
            if (string.IsNullOrWhiteSpace(SearchText)) return true;
            if (obj is not AttendanceRecord record) return false;

            return record.StudentName.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
                   record.StudentId.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
        }

        private async void LoadStatsAsync()
        {
            try 
            {
                // Simple stats
                var students = await _repository.GetAllStudentsAsync();
                TotalStudents = System.Linq.Enumerable.Count(students);
                
                var todayRecords = await _repository.GetAttendanceRecordsAsync(DateTime.Today);
                PresentToday = System.Linq.Enumerable.Count(todayRecords);
                
                // Populate Recent Activity
                RecentActivity.Clear();
                foreach (var record in todayRecords)
                {
                    RecentActivity.Add(record);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading stats: {ex.Message}");
            }
        }
    }
}
