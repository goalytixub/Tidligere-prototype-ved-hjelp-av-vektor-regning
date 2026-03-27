using System;
using System.Data.SQLite; // Husk: Installer via NuGet: System.Data.SQLite
using System.Drawing;     // Kun for Labels og Button, ikke OpenCvSharp
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace HandballTracking
{
    public partial class Form1 : Form
    {
        private VideoCapture camLeft, camRight, camTop;
        private Mat prevLeft, prevRight, prevTop;
        private bool trackingEnabled = false;

        // Kamera-posisjon i meter (juster etter eget mål)
        private readonly Vector3 camLeftPos = new Vector3(-2f, 0f, 1f);
        private readonly Vector3 camRightPos = new Vector3(2f, 0f, 1f);
        private readonly Vector3 camTopPos = new Vector3(0f, 3f, 2f);

        private const int FrameWidth = 1280;
        private const int FrameHeight = 720;

        // Hastighet
        private Vector3? lastPosition = null;
        private DateTime lastTime;

        // Database
        private SQLiteConnection db;

        public Form1()
        {
            InitializeComponent();
            KeyPreview = true;
            KeyDown += Form1_KeyDown;
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            camLeft = OpenCamera(0);
            camRight = OpenCamera(1);
            camTop = OpenCamera(2);

            if (camLeft == null || camRight == null || camTop == null)
            {
                MessageBox.Show("Kunne ikke åpne alle tre kameraene.");
                return;
            }

            InitDatabase();

            timer1.Interval = 33; // ~30 FPS
            timer1.Start();
        }

        private VideoCapture OpenCamera(int index)
        {
            var cap = new VideoCapture(index, VideoCaptureAPIs.DSHOW);
            if (!cap.IsOpened())
            {
                cap.Release();
                cap.Dispose();
                return null;
            }
            cap.FrameWidth = FrameWidth;
            cap.FrameHeight = FrameHeight;
            return cap;
        }

        private void Form1_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.T)
            {
                trackingEnabled = !trackingEnabled;
                btnStartStop.Text = trackingEnabled ? "Stopp" : "Start";
            }
        }

        private void BtnStartStop_Click(object sender, EventArgs e)
        {
            trackingEnabled = !trackingEnabled;
            btnStartStop.Text = trackingEnabled ? "Stopp" : "Start";
        }

        private void Timer1_Tick(object sender, EventArgs e)
        {
            if (!trackingEnabled) return;

            // Bruk vanlig using-blokk for C# <8
            using (Mat frameLeft = new Mat())
            using (Mat frameRight = new Mat())
            using (Mat frameTop = new Mat())
            {
                camLeft.Read(frameLeft);
                camRight.Read(frameRight);
                camTop.Read(frameTop);

                if (frameLeft.Empty() || frameRight.Empty() || frameTop.Empty()) return;

                OpenCvSharp.Point? centerLeft = FindBall(frameLeft, ref prevLeft);
                OpenCvSharp.Point? centerRight = FindBall(frameRight, ref prevRight);
                OpenCvSharp.Point? centerTop = FindBall(frameTop, ref prevTop);

                if (!centerLeft.HasValue || !centerRight.HasValue || !centerTop.HasValue) return;

                Vector3 dirLeft = PixelToDirection(centerLeft.Value, FrameWidth, FrameHeight);
                Vector3 dirRight = PixelToDirection(centerRight.Value, FrameWidth, FrameHeight);
                Vector3 dirTop = PixelToDirection(centerTop.Value, FrameWidth, FrameHeight);

                Vector3 ballPos = Triangulate(camLeftPos, dirLeft, camRightPos, dirRight, camTopPos, dirTop);

                DateTime now = DateTime.Now;
                float speed = 0f;
                if (lastPosition.HasValue)
                {
                    double dt = (now - lastTime).TotalSeconds;
                    if (dt > 0)
                    {
                        Vector3 v = (ballPos - lastPosition.Value) / (float)dt;
                        speed = v.Length();
                    }
                }

                lastPosition = ballPos;
                lastTime = now;

                SaveShot(ballPos, speed);

                DrawAndShow(frameLeft, centerLeft.Value, ballPos);

                lblSpeed.Text = $"Hastighet: {speed:0.00} m/s";
                lblPos.Text = $"Posisjon: ({ballPos.X:0.00},{ballPos.Y:0.00},{ballPos.Z:0.00}) m";
            }
        }

        private OpenCvSharp.Point? FindBall(Mat frame, ref Mat prevFrame)
        {
            using (Mat hsv = new Mat())
            {
                Cv2.CvtColor(frame, hsv, ColorConversionCodes.BGR2HSV);

                Scalar lower = new Scalar(10, 120, 120);
                Scalar upper = new Scalar(30, 255, 255);

                using (Mat mask = new Mat())
                {
                    Cv2.InRange(hsv, lower, upper, mask);
                    Cv2.FindContours(mask, out OpenCvSharp.Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                    if (contours.Length == 0) return null;

                    // Spesifiser generisk type for OrderByDescending
                    var c = contours.OrderByDescending<OpenCvSharp.Point[], double>(cnt => Cv2.ContourArea(cnt)).First();
                    Moments m = Cv2.Moments(c);
                    if (m.M00 == 0) return null;

                    return new OpenCvSharp.Point((int)(m.M10 / m.M00), (int)(m.M01 / m.M00));
                }
            }
        }

        private Vector3 PixelToDirection(OpenCvSharp.Point p, int width, int height)
        {
            float nx = (p.X - width / 2f) / (width / 2f);
            float ny = (p.Y - height / 2f) / (height / 2f);
            return Vector3.Normalize(new Vector3(nx, -ny, 1f));
        }

        private Vector3 Triangulate(Vector3 C1, Vector3 d1, Vector3 C2, Vector3 d2, Vector3 C3, Vector3 d3)
        {
            d1 = Vector3.Normalize(d1);
            d2 = Vector3.Normalize(d2);
            d3 = Vector3.Normalize(d3);

            Vector3 P = (C1 + C2 + C3) / 3f;

            for (int i = 0; i < 10; i++)
            {
                Vector3 p1 = ClosestPointOnLine(C1, d1, P);
                Vector3 p2 = ClosestPointOnLine(C2, d2, P);
                Vector3 p3 = ClosestPointOnLine(C3, d3, P);
                P = (p1 + p2 + p3) / 3f;
            }

            return P;
        }

        private Vector3 ClosestPointOnLine(Vector3 C, Vector3 d, Vector3 P)
        {
            Vector3 v = P - C;
            float t = Vector3.Dot(v, d);
            return C + t * d;
        }

        private void DrawAndShow(Mat frame, OpenCvSharp.Point center2D, Vector3 pos3D)
        {
            using (Mat display = frame.Clone())
            {
                Cv2.Circle(display, center2D, 10, Scalar.Green, 2);
                Cv2.PutText(display, $"({pos3D.X:0.00},{pos3D.Y:0.00},{pos3D.Z:0.00}) m",
                            new OpenCvSharp.Point(10, 30), HersheyFonts.HersheySimplex, 1.0, Scalar.Yellow, 2);

                pictureBox1.Image?.Dispose();
                pictureBox1.Image = BitmapConverter.ToBitmap(display);
            }
        }

        #region SQLite
        private void InitDatabase()
        {
            db = new SQLiteConnection("Data Source=shots.db");
            db.Open();

            string sql = @"CREATE TABLE IF NOT EXISTS Shots (
                               Time TEXT,
                               X REAL,
                               Y REAL,
                               Z REAL,
                               Speed REAL
                           )";
            using (SQLiteCommand cmd = new SQLiteCommand(sql, db))
            {
                cmd.ExecuteNonQuery();
            }
        }

        private void SaveShot(Vector3 pos, float speed)
        {
            string sql = @"INSERT INTO Shots (Time, X, Y, Z, Speed)
                           VALUES (@t, @x, @y, @z, @s)";
            using (SQLiteCommand cmd = new SQLiteCommand(sql, db))
            {
                cmd.Parameters.AddWithValue("@t", DateTime.Now.ToString("HH:mm:ss.fff"));
                cmd.Parameters.AddWithValue("@x", pos.X);
                cmd.Parameters.AddWithValue("@y", pos.Y);
                cmd.Parameters.AddWithValue("@z", pos.Z);
                cmd.Parameters.AddWithValue("@s", speed);
                cmd.ExecuteNonQuery();
            }
        }
        #endregion

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            timer1.Stop();

            camLeft?.Release(); camLeft?.Dispose();
            camRight?.Release(); camRight?.Dispose();
            camTop?.Release(); camTop?.Dispose();

            prevLeft?.Dispose();
            prevRight?.Dispose();
            prevTop?.Dispose();

            pictureBox1.Image?.Dispose();
            pictureBox1.Image = null;

            db?.Close();
        }
    }
}
