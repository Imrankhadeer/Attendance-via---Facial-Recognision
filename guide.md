# Setup Guide: Facial Recognition Attendance System

This guide will walk you through the process of setting up the project from scratch by pulling the code from GitHub.

---

## 📋 Prerequisites

Before starting, ensure you have the following installed on your system:

1.  **Git**: [Download Git](https://git-scm.com/downloads)
2.  **.NET 8 SDK**: [Download .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0)
3.  **PostgreSQL**: [Download PostgreSQL](https://www.postgresql.org/download/)
4.  **Python 3.x** (Optional, for automated DB setup): [Download Python](https://www.python.org/downloads/)
5.  **Visual Studio 2022** (Recommended) or **VS Code**.

---

## 🚀 Step 1: Clone the Repository

Open your terminal or command prompt and run the following command to clone the project:

```bash
git clone https://github.com/Imrankhadeer/Attendance-via---Facial-Recognision.git
cd "Attendance-via---Facial-Recognision"
```

---

## 🗄️ Step 2: Database Setup

### Option A: Automated Setup (Recommended)
1.  Install the required Python library:
    ```powershell
    pip install psycopg2-binary
    ```
2.  Open `setup_database.py` and ensure the `DB_PASSWORD` matches your PostgreSQL password.
3.  Run the setup script:
    ```powershell
    python setup_database.py
    ```

### Option B: Manual Setup
1.  Open your PostgreSQL management tool (like pgAdmin).
2.  Create a new database named `face_attendance`.
3.  Run the SQL script located at: `FaceAttendance.Data/Scripts/schema.sql`.

---

## 🧠 Step 3: AI Model Setup

The system uses the **InsightFace Buffalo_l** model for face detection and recognition.

1.  Ensure the folder `FaceAttendance.UI/buffalo_l` exists.
2.  Inside that folder, you should have:
    *   `det_10g.onnx` (Detection)
    *   `w600k_r50.onnx` (Recognition)
3.  *Note: These files are typically large. If they are missing after cloning, you must download the Buffalo_l package from the InsightFace model zoo and place them in that folder.*

---

## ⚙️ Step 4: Configuration

You must update the connection strings in **two** locations to match your PostgreSQL credentials:

1.  `FaceAttendance.UI/appsettings.json`
2.  `FaceAttendance.AdminWeb/appsettings.json`

**Update the password field:**
```json
"ConnectionStrings": {
  "DefaultConnection": "Host=localhost;Port=5432;Database=face_attendance;Username=postgres;Password=YOUR_POSTGRES_PASSWORD"
}
```

---

## 🖥️ Step 5: Running the System

You need to run two separate applications:

### 1. The Face Recognition Camera (UI)
This app stays in the classroom/entrance to capture faces.
```powershell
cd FaceAttendance.UI
dotnet run
```

### 2. The Admin Web Portal
This app is used by admins and faculty to manage logs and sessions.
```powershell
cd FaceAttendance.AdminWeb
dotnet run
```
*   **Web URL**: `http://localhost:5177`
*   **Default Admin Admin ID**: `admin`
*   **Default Admin Password**: `admin123`

---

## 🛠 Troubleshooting

*   **Camera Not Opening**: Ensure no other app (like Zoom or Teams) is using your webcam.
*   **Database Connection Failed**: Double-check your password in `appsettings.json` and ensure the PostgreSQL service is running.
*   **Model Load Error**: Check if the `.onnx` files are in the `bin/Debug/net8.0-windows/buffalo_l` directory after building.

---

**Happy Coding!** 🚀
