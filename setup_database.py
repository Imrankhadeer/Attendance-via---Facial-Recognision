import psycopg2
from psycopg2.extensions import ISOLATION_LEVEL_AUTOCOMMIT
import os
import sys

# Configuration 
# Change these if your postgres installation uses different credentials
DB_HOST = "localhost"
DB_PORT = "5432"
DB_USER = "postgres"
DB_PASSWORD = "yourpassword" # Default password used in README.md
TARGET_DB = "face_attendance"

# Path to the schema SQL file
SCHEMA_FILE_PATH = os.path.join("FaceAttendance.Data", "Scripts", "schema.sql")

def create_database():
    """Connect to the default postgres database and create the target database if it doesn't exist."""
    print(f"[*] Connecting to PostgreSQL as user '{DB_USER}'...")
    try:
        # Connect to the default 'postgres' database to create the new one
        conn = psycopg2.connect(
            dbname="postgres",
            user=DB_USER,
            password=DB_PASSWORD,
            host=DB_HOST,
            port=DB_PORT
        )
        
        # Must set autocommit isolation level to create a database
        conn.set_isolation_level(ISOLATION_LEVEL_AUTOCOMMIT)
        cur = conn.cursor()
        
        print(f"[*] Checking if database '{TARGET_DB}' exists...")
        cur.execute(f"SELECT 1 FROM pg_catalog.pg_database WHERE datname = '{TARGET_DB}'")
        exists = cur.fetchone()
        
        if not exists:
            print(f"[*] Creating database '{TARGET_DB}'...")
            cur.execute(f"CREATE DATABASE {TARGET_DB}")
            print(f"[+] Database '{TARGET_DB}' created successfully!")
        else:
            print(f"[!] Database '{TARGET_DB}' already exists. Skipping creation.")
            
        cur.close()
        conn.close()
        return True
        
    except psycopg2.OperationalError as e:
        print("[-] Connection Error. Please verify your PostgreSQL server is running and credentials are correct.")
        print(f"[-] Details: {e}")
        return False
    except Exception as e:
        print(f"[-] Error creating database: {e}")
        return False

def setup_schema():
    """Connect to the newly created database and execute the schema SQL script."""
    if not os.path.exists(SCHEMA_FILE_PATH):
        print(f"[-] Schema file not found at: {SCHEMA_FILE_PATH}")
        print("[-] Please ensure you are running this script from the root project directory.")
        return False
        
    try:
        print(f"[*] Reading schema from {SCHEMA_FILE_PATH}...")
        with open(SCHEMA_FILE_PATH, 'r', encoding='utf-8') as file:
            schema_sql = file.read()
            
        print(f"[*] Connecting to database '{TARGET_DB}'...")
        conn = psycopg2.connect(
            dbname=TARGET_DB,
            user=DB_USER,
            password=DB_PASSWORD,
            host=DB_HOST,
            port=DB_PORT
        )
        # Enable autocommit or commit manually. Let's start a transaction and commit.
        conn.autocommit = False 
        cur = conn.cursor()
        
        print("[*] Executing schema script...")
        cur.execute(schema_sql)
        
        conn.commit()
        print("[+] Schema executed successfully! Tables created/updated.")
        
        cur.close()
        conn.close()
        return True
        
    except psycopg2.Error as e:
        print(f"[-] Database Error while executing schema: {e}")
        return False
    except Exception as e:
        print(f"[-] Error: {e}")
        return False

if __name__ == "__main__":
    print(f"=== Database Setup Automation ===")
    print("Note: This script requires the 'psycopg2' library.")
    print("If you haven't installed it, run: pip install psycopg2\n")
    
    if create_database():
        print()
        if setup_schema():
            print("\n[SUCCESS] Setup complete! The database is ready to be used.")
            sys.exit(0)
    
    print("\n[FAILED] Setup encountered an error.")
    sys.exit(1)
