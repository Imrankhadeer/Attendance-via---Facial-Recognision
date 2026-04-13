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
This is the easiest way to set up your PostgreSQL database.
1.  **Install requirements**: Run the following in your terminal:
    ```powershell
    pip install psycopg2-binary
    ```
2.  **Configuration**: Open `setup_database.py` and update the `DB_PASSWORD` variable (line 12) if your PostgreSQL password is not `yourpassword`.
3.  **Run the script**:
    ```powershell
    python setup_database.py
    ```
    *This will create the `face_attendance` database and all necessary tables automatically.*

### Option B: Manual Setup
1.  Open **pgAdmin 4** or your preferred PostgreSQL tool.
2.  Create a new database named `face_attendance`.
3.  Open the Query Tool and execute the SQL script from: `FaceAttendance.Data/Scripts/schema.sql`.

---

## 🧠 Step 3: AI Model Setup (Buffalo_l)

The system relies on the **InsightFace Buffalo_l** model suite for high-accuracy face detection and recognition. Due to their size, these files are **excluded from Git** to keep the repository lightweight.

1.  **Create the directory**: Ensure the folder `FaceAttendance.UI/buffalo_l` exists.
2.  **Download & Place Files**: You need to place the following `.onnx` files inside that folder:
    *   `det_10g.onnx` (~17 MB) - Face Detection
    *   `w600k_r50.onnx` (~174 MB) - Face Recognition
    *   `1k3d68.onnx` (~143 MB) - Landmark Detection
    *   `2d106det.onnx` (~5 MB) - Secondary detection
    *   `genderage.onnx` (~1.3 MB) - Attribute analysis
3.  **Download Source**: You can download these from the official [InsightFace Releases](https://github.com/deepinsight/insightface/releases/tag/v0.7) (look for `buffalo_l.zip`).
4.  **Verification**: After placing them, ensure they are set to "Copy to Output Directory" in Visual Studio if they don't appear in your `bin` folder.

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
