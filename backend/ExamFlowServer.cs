using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace ExamFlowServer
{
    public class UserRecord
    {
        public int id { get; set; }
        public string full_name { get; set; }
        public string email { get; set; }
        public string role { get; set; }
        public string student_id { get; set; }
        public string password_hash { get; set; }
        public string created_at { get; set; }
    }

    public class SessionRecord
    {
        public string token { get; set; }
        public int user_id { get; set; }
        public string created_at { get; set; }
    }

    public class StudentRecord
    {
        public string id { get; set; }
        public string name { get; set; }
        public string branch { get; set; }
        public string semester { get; set; }
        public string subject_code { get; set; }
    }

    public class HallRecord
    {
        public int id { get; set; }
        public string room_number { get; set; }
        public int rows { get; set; }
        public int columns { get; set; }
        public int benches_per_row { get; set; }
        public int total_capacity { get; set; }
        public string status { get; set; }
        public string room_type { get; set; }
    }

    public class ScheduleRecord
    {
        public int id { get; set; }
        public string exam_date { get; set; }
        public string exam_time { get; set; }
        public string subject { get; set; }
        public string branch { get; set; }
        public string exam_type { get; set; }
    }

    public class AllocationRecord
    {
        public int id { get; set; }
        public int schedule_id { get; set; }
        public string student_id { get; set; }
        public string student_name { get; set; }
        public string branch { get; set; }
        public string semester { get; set; }
        public string subject_code { get; set; }
        public int hall_id { get; set; }
        public string room_number { get; set; }
        public int rows { get; set; }
        public int columns { get; set; }
        public int row_num { get; set; }
        public int col_num { get; set; }
        public string seat_label { get; set; }
    }

    public class NotificationRecord
    {
        public int id { get; set; }
        public string type { get; set; }
        public string title { get; set; }
        public string message { get; set; }
        public string actor { get; set; }
        public string created_at { get; set; }
    }

    public class DatabaseStore
    {
        public List<UserRecord> users { get; set; }
        public List<SessionRecord> sessions { get; set; }
        public List<StudentRecord> students { get; set; }
        public List<HallRecord> halls { get; set; }
        public List<ScheduleRecord> schedules { get; set; }
        public List<AllocationRecord> allocations { get; set; }
        public List<NotificationRecord> notifications { get; set; }
        public int nextUserId { get; set; }
        public int nextHallId { get; set; }
        public int nextScheduleId { get; set; }
        public int nextAllocationId { get; set; }
        public int nextNotificationId { get; set; }

        public DatabaseStore()
        {
            users = new List<UserRecord>();
            sessions = new List<SessionRecord>();
            students = new List<StudentRecord>();
            halls = new List<HallRecord>();
            schedules = new List<ScheduleRecord>();
            allocations = new List<AllocationRecord>();
            notifications = new List<NotificationRecord>();
            nextUserId = 1;
            nextHallId = 1;
            nextScheduleId = 1;
            nextAllocationId = 1;
            nextNotificationId = 1;
        }
    }

    public class SimpleRequest
    {
        public string HttpMethod { get; set; }
        public string Path { get; set; }
        public Dictionary<string, string> Query { get; set; }
        public Dictionary<string, string> Headers { get; set; }
        public string Body { get; set; }
    }

    public class SimpleResponse
    {
        public NetworkStream Stream { get; set; }
        public bool Sent { get; set; }
    }

    class Program
    {
        private static readonly object DbLock = new object();
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 67108864 };
        private static string BaseDir;
        private static string FrontendDir;
        private static string DbFile;
        private static DatabaseStore Store;

        static void Main(string[] args)
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            BaseDir = Directory.GetParent(exeDir).FullName;
            if (!Directory.Exists(Path.Combine(BaseDir, "frontend")))
            {
                BaseDir = Directory.GetCurrentDirectory();
            }
            FrontendDir = Path.Combine(BaseDir, "frontend");
            DbFile = Path.Combine(BaseDir, "backend", "examflow_db.json");

            int port = 5000;
            if (args.Length > 0)
            {
                int parsed;
                if (int.TryParse(args[0], out parsed)) port = parsed;
            }

            InitDb();

            TcpListener listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();

            Console.WriteLine(string.Format("ExamFlow Exam Hall Allocator running at http://127.0.0.1:{0}/", port));
            Console.WriteLine("Default demo login: admin@examflow.edu / admin123");
            Console.WriteLine("Frontend directory: " + FrontendDir);
            Console.WriteLine("Central database: " + DbFile);

            while (true)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Listener error: " + ex.Message);
                    break;
                }
            }
        }

        private static string HashPassword(string password, string saltHex)
        {
            if (string.IsNullOrEmpty(saltHex))
            {
                byte[] saltBytes = new byte[16];
                using (var rng = new RNGCryptoServiceProvider())
                {
                    rng.GetBytes(saltBytes);
                }
                saltHex = BitConverter.ToString(saltBytes).Replace("-", "").ToLowerInvariant();
            }
            byte[] salt = Encoding.UTF8.GetBytes(saltHex);
            using (var pbkdf2 = new Rfc2898DeriveBytes(password, salt, 50000))
            {
                byte[] derived = pbkdf2.GetBytes(32);
                string hex = BitConverter.ToString(derived).Replace("-", "").ToLowerInvariant();
                return saltHex + "$" + hex;
            }
        }

        private static bool VerifyPassword(string password, string stored)
        {
            if (string.IsNullOrEmpty(stored) || !stored.Contains("$")) return false;
            string[] parts = stored.Split(new[] { '$' }, 2);
            string candidate = HashPassword(password, parts[0]);
            return string.Equals(candidate, stored, StringComparison.OrdinalIgnoreCase);
        }

        private static string NewToken()
        {
            byte[] bytes = new byte[24];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            return Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
        }

        private static void SaveDb()
        {
            string dir = Path.GetDirectoryName(DbFile);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(DbFile, Json.Serialize(Store), Encoding.UTF8);
        }

        private static void AddNotification(string type, string title, string message, string actor)
        {
            Store.notifications.Add(new NotificationRecord
            {
                id = Store.nextNotificationId++,
                type = type ?? "info",
                title = title ?? "",
                message = message ?? "",
                actor = actor ?? "System",
                created_at = DateTime.UtcNow.ToString("o")
            });
            if (Store.notifications.Count > 200)
            {
                Store.notifications.RemoveRange(0, Store.notifications.Count - 200);
            }
        }

        private static void InitDb()
        {
            lock (DbLock)
            {
                if (File.Exists(DbFile))
                {
                    try
                    {
                        string raw = File.ReadAllText(DbFile, Encoding.UTF8);
                        Store = Json.Deserialize<DatabaseStore>(raw) ?? new DatabaseStore();
                    }
                    catch
                    {
                        Store = new DatabaseStore();
                    }
                }
                else
                {
                    Store = new DatabaseStore();
                }

                if (Store.users == null) Store.users = new List<UserRecord>();
                if (Store.sessions == null) Store.sessions = new List<SessionRecord>();
                if (Store.students == null) Store.students = new List<StudentRecord>();
                if (Store.halls == null) Store.halls = new List<HallRecord>();
                if (Store.schedules == null) Store.schedules = new List<ScheduleRecord>();
                if (Store.allocations == null) Store.allocations = new List<AllocationRecord>();
                if (Store.notifications == null) Store.notifications = new List<NotificationRecord>();
                foreach (var st in Store.students)
                {
                    if (st.semester == null) st.semester = "";
                    if (st.subject_code == null) st.subject_code = "";
                }
                foreach (var h in Store.halls)
                {
                    if (string.IsNullOrEmpty(h.room_type)) h.room_type = "Exam Hall";
                    if (h.benches_per_row <= 0) h.benches_per_row = h.columns > 0 ? h.columns : 1;
                    if (h.total_capacity <= 0) h.total_capacity = h.rows * h.columns;
                }
                foreach (var al in Store.allocations)
                {
                    if (al.semester == null) al.semester = "";
                    if (al.subject_code == null) al.subject_code = "";
                }
                foreach (var s in Store.schedules) { if (string.IsNullOrEmpty(s.exam_type)) s.exam_type = "Theory"; }

                SeedUserIfMissing("Exam Administrator", "admin@examflow.edu", "admin", "", "admin123");
                SeedUserIfMissing("Exam Administrator", "admin@examhall.edu", "admin", "", "admin123");
                SeedUserIfMissing("Prof. Meera Nair", "staff@examflow.edu", "staff", "", "staff123");
                SeedUserIfMissing("Aarav Sharma", "student@examflow.edu", "student", "2026CSE001", "student123");

                if (Store.notifications.Count == 0)
                {
                    AddNotification("info", "ExamFlow System Ready", "Central database initialized with role-based access control.", "System");
                }
                SaveDb();
            }
        }

        private static void SeedUserIfMissing(string fullName, string email, string role, string studentId, string password)
        {
            if (!Store.users.Any(u => string.Equals(u.email, email, StringComparison.OrdinalIgnoreCase)))
            {
                Store.users.Add(new UserRecord
                {
                    id = Store.nextUserId++,
                    full_name = fullName,
                    email = email,
                    role = role,
                    student_id = studentId ?? "",
                    password_hash = HashPassword(password, null),
                    created_at = DateTime.UtcNow.ToString("o")
                });
            }
        }

        private static string ReasonPhrase(int code)
        {
            if (code == 200) return "OK";
            if (code == 201) return "Created";
            if (code == 204) return "No Content";
            if (code == 400) return "Bad Request";
            if (code == 401) return "Unauthorized";
            if (code == 403) return "Forbidden";
            if (code == 404) return "Not Found";
            if (code == 405) return "Method Not Allowed";
            if (code == 409) return "Conflict";
            return "Internal Server Error";
        }

        private static void WriteHttpResponse(SimpleResponse resp, int statusCode, string contentType, byte[] body, string extraHeaders)
        {
            if (resp.Sent) return;
            resp.Sent = true;
            byte[] data = body ?? new byte[0];
            var sb = new StringBuilder();
            sb.AppendFormat("HTTP/1.1 {0} {1}\r\n", statusCode, ReasonPhrase(statusCode));
            sb.AppendFormat("Content-Type: {0}\r\n", contentType);
            sb.AppendFormat("Content-Length: {0}\r\n", data.Length);
            sb.Append("Access-Control-Allow-Origin: *\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, PUT, DELETE, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type, Authorization\r\n");
            sb.Append("Connection: close\r\n");
            if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
            sb.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            resp.Stream.Write(headerBytes, 0, headerBytes.Length);
            if (data.Length > 0) resp.Stream.Write(data, 0, data.Length);
            resp.Stream.Flush();
        }

        private static void SendJson(SimpleResponse resp, int statusCode, object payload)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(Json.Serialize(payload));
            WriteHttpResponse(resp, statusCode, "application/json; charset=utf-8", bytes, null);
        }

        private static Dictionary<string, object> ReadJsonBody(SimpleRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Body)) return new Dictionary<string, object>();
            return Json.Deserialize<Dictionary<string, object>>(req.Body) ?? new Dictionary<string, object>();
        }

        private static string GetString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                return Convert.ToString(val);
            }
            return fallback;
        }

        private static int GetInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                int parsed;
                if (int.TryParse(Convert.ToString(val), out parsed)) return parsed;
            }
            return fallback;
        }

        private static bool GetBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                bool parsed;
                if (bool.TryParse(Convert.ToString(val), out parsed)) return parsed;
            }
            return fallback;
        }

        private static string ExtractToken(SimpleRequest req)
        {
            string auth;
            if (req.Headers.TryGetValue("authorization", out auth) && !string.IsNullOrEmpty(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return auth.Substring(7).Trim();
            }
            string qToken;
            if (req.Query.TryGetValue("token", out qToken) && !string.IsNullOrEmpty(qToken)) return qToken;
            return null;
        }

        private static UserRecord Authenticate(SimpleRequest req, SimpleResponse resp)
        {
            string token = ExtractToken(req);
            if (string.IsNullOrEmpty(token))
            {
                SendJson(resp, 401, new { error = "Authentication required. Please log in." });
                return null;
            }
            SessionRecord sess = Store.sessions.FirstOrDefault(s => s.token == token);
            if (sess == null)
            {
                SendJson(resp, 401, new { error = "Session expired or invalid. Please log in again." });
                return null;
            }
            UserRecord user = Store.users.FirstOrDefault(u => u.id == sess.user_id);
            if (user == null)
            {
                SendJson(resp, 401, new { error = "User not found." });
                return null;
            }
            return user;
        }

        private static object SanitizeUser(UserRecord u)
        {
            return new
            {
                id = u.id,
                full_name = u.full_name,
                email = u.email,
                role = u.role,
                student_id = u.student_id ?? "",
                created_at = u.created_at
            };
        }

        private static List<StudentRecord> FilterStudentsByBranch(List<StudentRecord> students, string scheduleBranch)
        {
            if (string.IsNullOrWhiteSpace(scheduleBranch)) return new List<StudentRecord>(students);
            string raw = scheduleBranch.Trim();
            if (string.Equals(raw, "all", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "all branches", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "all branch", StringComparison.OrdinalIgnoreCase))
            {
                return new List<StudentRecord>(students);
            }
            var allowed = new HashSet<string>(
                raw.Split(',').Select(b => b.Trim().ToUpperInvariant()).Where(b => b.Length > 0)
            );
            if (allowed.Count == 0 || allowed.Contains("ALL") || allowed.Contains("ALL BRANCHES"))
            {
                return new List<StudentRecord>(students);
            }
            return students.Where(s => allowed.Contains((s.branch ?? "").Trim().ToUpperInvariant())).ToList();
        }

        private static Dictionary<string, object> AllocateSeats(List<StudentRecord> students, List<HallRecord> halls, bool antiCheating, bool avoidDiagonal)
        {
            var usableHalls = halls.Where(h => !string.Equals(h.status ?? "available", "maintenance", StringComparison.OrdinalIgnoreCase))
                .OrderBy(h => h.room_number, StringComparer.OrdinalIgnoreCase)
                .ToList();
            int totalCapacity = usableHalls.Sum(h => h.total_capacity > 0 ? h.total_capacity : (h.rows * h.columns));
            var warnings = new List<string>();
            var allocations = new List<AllocationRecord>();

            if (students.Count == 0)
            {
                warnings.Add("No eligible students found for this exam branch.");
                return new Dictionary<string, object>
                {
                    { "allocations", allocations },
                    { "unassigned", new List<StudentRecord>() },
                    { "warnings", warnings },
                    { "stats", new { total_students = 0, total_capacity = totalCapacity, assigned = 0, unassigned = 0, adjacency_conflicts = 0, halls_used = 0 } }
                };
            }

            if (usableHalls.Count == 0)
            {
                warnings.Add("No available exam halls selected or configured.");
                return new Dictionary<string, object>
                {
                    { "allocations", allocations },
                    { "unassigned", students },
                    { "warnings", warnings },
                    { "stats", new { total_students = students.Count, total_capacity = 0, assigned = 0, unassigned = students.Count, adjacency_conflicts = 0, halls_used = 0 } }
                };
            }

            // Interleave students by Branch AND Subject_Code so adjacent seats avoid same Branch and same Subject_Code
            var groupQueues = new Dictionary<string, Queue<StudentRecord>>();
            foreach (var st in students.OrderBy(s => (s.branch ?? "").ToUpperInvariant()).ThenBy(s => (s.subject_code ?? "").ToUpperInvariant()).ThenBy(s => s.id))
            {
                string br = (st.branch ?? "").Trim().ToUpperInvariant();
                string sc = (st.subject_code ?? "").Trim().ToUpperInvariant();
                string key = br + "|" + sc;
                if (!groupQueues.ContainsKey(key)) groupQueues[key] = new Queue<StudentRecord>();
                groupQueues[key].Enqueue(st);
            }

            int adjacencyConflicts = 0;
            var hallsUsed = new HashSet<string>();

            foreach (var hall in usableHalls)
            {
                int hallCap = hall.total_capacity > 0 ? Math.Min(hall.total_capacity, hall.rows * hall.columns) : (hall.rows * hall.columns);
                int seatedInHall = 0;
                string[,] branchGrid = new string[hall.rows, hall.columns];
                string[,] subjGrid = new string[hall.rows, hall.columns];
                for (int r = 0; r < hall.rows; r++)
                {
                    for (int c = 0; c < hall.columns; c++)
                    {
                        if (seatedInHall >= hallCap) break;
                        var available = groupQueues.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).ToList();
                        if (available.Count == 0) break;

                        var forbiddenBranches = new HashSet<string>();
                        var forbiddenSubjects = new HashSet<string>();
                        if (antiCheating)
                        {
                            if (c > 0)
                            {
                                if (!string.IsNullOrEmpty(branchGrid[r, c - 1])) forbiddenBranches.Add(branchGrid[r, c - 1]);
                                if (!string.IsNullOrEmpty(subjGrid[r, c - 1])) forbiddenSubjects.Add(subjGrid[r, c - 1]);
                            }
                            if (r > 0)
                            {
                                if (!string.IsNullOrEmpty(branchGrid[r - 1, c])) forbiddenBranches.Add(branchGrid[r - 1, c]);
                                if (!string.IsNullOrEmpty(subjGrid[r - 1, c])) forbiddenSubjects.Add(subjGrid[r - 1, c]);
                            }
                            if (avoidDiagonal && r > 0)
                            {
                                if (c > 0)
                                {
                                    if (!string.IsNullOrEmpty(branchGrid[r - 1, c - 1])) forbiddenBranches.Add(branchGrid[r - 1, c - 1]);
                                    if (!string.IsNullOrEmpty(subjGrid[r - 1, c - 1])) forbiddenSubjects.Add(subjGrid[r - 1, c - 1]);
                                }
                                if (c + 1 < hall.columns)
                                {
                                    if (!string.IsNullOrEmpty(branchGrid[r - 1, c + 1])) forbiddenBranches.Add(branchGrid[r - 1, c + 1]);
                                    if (!string.IsNullOrEmpty(subjGrid[r - 1, c + 1])) forbiddenSubjects.Add(subjGrid[r - 1, c + 1]);
                                }
                            }
                        }

                        var strictValid = available.Where(k =>
                        {
                            string[] pts = k.Split('|');
                            string b = pts[0];
                            string s = pts.Length > 1 ? pts[1] : "";
                            return !forbiddenBranches.Contains(b) && (string.IsNullOrEmpty(s) || !forbiddenSubjects.Contains(s));
                        }).ToList();

                        List<string> pool;
                        if (strictValid.Count > 0)
                        {
                            pool = strictValid;
                        }
                        else
                        {
                            var softValid = available.Where(k =>
                            {
                                string[] pts = k.Split('|');
                                string b = pts[0];
                                string s = pts.Length > 1 ? pts[1] : "";
                                return (string.IsNullOrEmpty(s) || !forbiddenSubjects.Contains(s)) || !forbiddenBranches.Contains(b);
                            }).ToList();
                            pool = softValid.Count > 0 ? softValid : available;
                            if (antiCheating) adjacencyConflicts++;
                        }

                        string chosenKey = pool.OrderByDescending(k => groupQueues[k].Count).First();
                        StudentRecord student = groupQueues[chosenKey].Dequeue();
                        string[] chosenParts = chosenKey.Split('|');
                        branchGrid[r, c] = chosenParts[0];
                        subjGrid[r, c] = chosenParts.Length > 1 ? chosenParts[1] : "";
                        seatedInHall++;
                        hallsUsed.Add(hall.room_number);

                        allocations.Add(new AllocationRecord
                        {
                            id = 0,
                            schedule_id = 0,
                            student_id = student.id,
                            student_name = student.name,
                            branch = student.branch,
                            semester = student.semester ?? "",
                            subject_code = student.subject_code ?? "",
                            hall_id = hall.id,
                            room_number = hall.room_number,
                            rows = hall.rows,
                            columns = hall.columns,
                            row_num = r + 1,
                            col_num = c + 1,
                            seat_label = string.Format("R{0}-C{1}", r + 1, c + 1)
                        });
                    }
                    if (seatedInHall >= hallCap) break;
                }
            }

            var unassigned = new List<StudentRecord>();
            foreach (var q in groupQueues.Values)
            {
                while (q.Count > 0) unassigned.Add(q.Dequeue());
            }

            if (students.Count > totalCapacity || unassigned.Count > 0)
            {
                warnings.Add(string.Format("Capacity Exceeded: {0} student(s) could not be seated (Eligible students: {1}, Total room capacity: {2}).", unassigned.Count, students.Count, totalCapacity));
            }
            if (adjacencyConflicts > 0)
            {
                warnings.Add(string.Format("{0} seat(s) had unavoidable same-branch or same-subject neighbors because one group had significantly more students than others.", adjacencyConflicts));
            }

            return new Dictionary<string, object>
            {
                { "allocations", allocations },
                { "unassigned", unassigned },
                { "warnings", warnings },
                { "stats", new { total_students = students.Count, total_capacity = totalCapacity, assigned = allocations.Count, unassigned = unassigned.Count, adjacency_conflicts = adjacencyConflicts, halls_used = hallsUsed.Count } }
            };
        }

        private static List<object> AnalyzeConflicts()
        {
            var conflicts = new List<object>();
            var availableHalls = Store.halls.Where(h => !string.Equals(h.status ?? "available", "maintenance", StringComparison.OrdinalIgnoreCase)).ToList();
            int totalCapacity = availableHalls.Sum(h => h.total_capacity > 0 ? h.total_capacity : (h.rows * h.columns));

            foreach (var sc in Store.schedules)
            {
                var eligible = FilterStudentsByBranch(Store.students, sc.branch);
                if (eligible.Count > totalCapacity)
                {
                    conflicts.Add(new
                    {
                        severity = "error",
                        category = "Capacity Deficit",
                        title = string.Format("{0} ({1})", sc.subject, sc.exam_date),
                        detail = string.Format("{0} eligible students exceed total available hall capacity ({1} seats).", eligible.Count, totalCapacity)
                    });
                }
            }

            var bySlot = Store.schedules.GroupBy(s => (s.exam_date + " " + s.exam_time).Trim()).ToList();
            foreach (var group in bySlot)
            {
                var list = group.ToList();
                if (list.Count > 1)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        for (int j = i + 1; j < list.Count; j++)
                        {
                            var e1 = new HashSet<string>(FilterStudentsByBranch(Store.students, list[i].branch).Select(s => s.id));
                            var e2 = FilterStudentsByBranch(Store.students, list[j].branch).Select(s => s.id);
                            int overlap = e2.Count(id => e1.Contains(id));
                            if (overlap > 0)
                            {
                                conflicts.Add(new
                                {
                                    severity = "error",
                                    category = "Student Timetable Clash",
                                    title = string.Format("{0}: {1} vs {2}", group.Key, list[i].subject, list[j].subject),
                                    detail = string.Format("{0} student(s) are scheduled for two exams at the exact same date & time.", overlap)
                                });
                            }
                        }
                    }

                    var hallUsage = new Dictionary<string, List<string>>();
                    foreach (var sc in list)
                    {
                        var rooms = Store.allocations.Where(a => a.schedule_id == sc.id).Select(a => a.room_number).Distinct();
                        foreach (var room in rooms)
                        {
                            if (!hallUsage.ContainsKey(room)) hallUsage[room] = new List<string>();
                            hallUsage[room].Add(sc.subject);
                        }
                    }
                    foreach (var kv in hallUsage)
                    {
                        if (kv.Value.Count > 1)
                        {
                            conflicts.Add(new
                            {
                                severity = "error",
                                category = "Hall Double-Booking",
                                title = string.Format("{0} at {1}", kv.Key, group.Key),
                                detail = string.Format("Hall {0} is allocated simultaneously to: {1}.", kv.Key, string.Join(", ", kv.Value))
                            });
                        }
                    }
                }
            }

            foreach (var sc in Store.schedules)
            {
                var eligible = FilterStudentsByBranch(Store.students, sc.branch);
                int assignedCount = Store.allocations.Count(a => a.schedule_id == sc.id);
                if (eligible.Count > 0 && assignedCount == 0)
                {
                    conflicts.Add(new
                    {
                        severity = "warning",
                        category = "Pending Allocation",
                        title = string.Format("{0} ({1})", sc.subject, sc.exam_date),
                        detail = string.Format("Seating plan has not been generated yet for {0} eligible student(s).", eligible.Count)
                    });
                }
                else if (eligible.Count > 0 && assignedCount < eligible.Count)
                {
                    conflicts.Add(new
                    {
                        severity = "warning",
                        category = "Unassigned Students",
                        title = string.Format("{0} ({1})", sc.subject, sc.exam_date),
                        detail = string.Format("{0} of {1} eligible student(s) do not have seats.", eligible.Count - assignedCount, eligible.Count)
                    });
                }
            }

            return conflicts;
        }

        private static string CsvEscape(string s)
        {
            string val = s ?? "";
            if (val.Contains(",") || val.Contains("\"") || val.Contains("\n"))
            {
                return "\"" + val.Replace("\"", "\"\"") + "\"";
            }
            return val;
        }

        private static string CleanXmlText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == 0x9 || ch == 0xA || ch == 0xD || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD))
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }

        private static string XmlEscape(string s)
        {
            string clean = CleanXmlText(s);
            return clean
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&apos;");
        }

        private static string ColIndexToLetter(int indexZeroBased)
        {
            int n = indexZeroBased + 1;
            string col = "";
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                col = (char)('A' + rem) + col;
                n = (n - 1) / 26;
            }
            return col;
        }

        private static int CellRefToColIndex(string cellRef)
        {
            if (string.IsNullOrEmpty(cellRef)) return -1;
            int col = 0;
            bool found = false;
            for (int i = 0; i < cellRef.Length; i++)
            {
                char ch = char.ToUpperInvariant(cellRef[i]);
                if (ch >= 'A' && ch <= 'Z')
                {
                    col = col * 26 + (ch - 'A' + 1);
                    found = true;
                }
                else
                {
                    break;
                }
            }
            return found ? (col - 1) : -1;
        }

        private static void WriteZipEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
            {
                writer.Write(content);
            }
        }

        private static byte[] BuildXlsxBytes(string sheetName, string[] headers, List<string[]> rows)
        {
            string safeSheetName = XmlEscape(string.IsNullOrWhiteSpace(sheetName) ? "Sheet1" : (sheetName.Length > 31 ? sheetName.Substring(0, 31) : sheetName));
            var widths = new int[headers.Length];
            for (int c = 0; c < headers.Length; c++)
            {
                widths[c] = Math.Max(12, (headers[c] ?? "").Length + 4);
            }
            foreach (var r in rows)
            {
                for (int c = 0; c < Math.Min(headers.Length, r.Length); c++)
                {
                    int len = (r[c] ?? "").Length + 3;
                    if (len > widths[c]) widths[c] = Math.Min(42, len);
                }
            }

            var sheetXml = new StringBuilder();
            sheetXml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sheetXml.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sheetXml.Append("<cols>");
            for (int c = 0; c < headers.Length; c++)
            {
                sheetXml.AppendFormat("<col min=\"{0}\" max=\"{0}\" width=\"{1}\" customWidth=\"1\"/>", c + 1, widths[c]);
            }
            sheetXml.Append("</cols><sheetData>");

            sheetXml.Append("<row r=\"1\">");
            for (int c = 0; c < headers.Length; c++)
            {
                string cref = ColIndexToLetter(c) + "1";
                sheetXml.AppendFormat("<c r=\"{0}\" t=\"inlineStr\" s=\"1\"><is><t>{1}</t></is></c>", cref, XmlEscape(headers[c] ?? ""));
            }
            sheetXml.Append("</row>");

            for (int rIdx = 0; rIdx < rows.Count; rIdx++)
            {
                int excelRow = rIdx + 2;
                string[] rowVals = rows[rIdx];
                sheetXml.AppendFormat("<row r=\"{0}\">", excelRow);
                for (int c = 0; c < headers.Length; c++)
                {
                    string val = c < rowVals.Length ? (rowVals[c] ?? "") : "";
                    string cref = ColIndexToLetter(c) + excelRow.ToString();
                    sheetXml.AppendFormat("<c r=\"{0}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{1}</t></is></c>", cref, XmlEscape(val));
                }
                sheetXml.Append("</row>");
            }
            sheetXml.Append("</sheetData></worksheet>");

            string contentTypes = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                "</Types>";

            string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>";

            string workbookXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                "<sheets><sheet name=\"" + safeSheetName + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

            string workbookRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                "</Relationships>";

            string stylesXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                "<fonts count=\"2\">" +
                "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
                "</fonts>" +
                "<fills count=\"3\">" +
                "<fill><patternFill patternType=\"none\"/></fill>" +
                "<fill><patternFill patternType=\"gray125\"/></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF0F4C81\"/></patternFill></fill>" +
                "</fills>" +
                "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"2\">" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
                "</cellXfs>" +
                "</styleSheet>";

            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    WriteZipEntry(archive, "[Content_Types].xml", contentTypes);
                    WriteZipEntry(archive, "_rels/.rels", rels);
                    WriteZipEntry(archive, "xl/workbook.xml", workbookXml);
                    WriteZipEntry(archive, "xl/_rels/workbook.xml.rels", workbookRels);
                    WriteZipEntry(archive, "xl/styles.xml", stylesXml);
                    WriteZipEntry(archive, "xl/worksheets/sheet1.xml", sheetXml.ToString());
                }
                return ms.ToArray();
            }
        }

        private static List<string[]> BuildSampleTemplateRows()
        {
            string[] cseNames = { "Aarav Sharma", "Diya Patel", "Rohan Verma", "Ananya Nair", "Kabir Singh", "Meera Iyer", "Vikram Rao", "Sneha Reddy", "Aditya Joshi", "Pooja Kulkarni" };
            string[] eceNames = { "Arjun Mehta", "Neha Gupta", "Siddharth Das", "Kavya Menon", "Nikhil Tiwari", "Riya Kapoor", "Pranav Bansal", "Ishita Roy", "Karan Malhotra", "Tanvi Deshmukh" };
            string[] meNames = { "Devansh Khanna", "Sanya Bhatia", "Harshvardhan Gill", "Nandini Bose", "Yashwant Sinha", "Shruti Chawla", "Manav Sengupta", "Aditi Kulkarni", "Tarun Agrawal", "Kritika Saxena" };

            var rows = new List<string[]>();
            for (int i = 0; i < 10; i++)
            {
                rows.Add(new[] { string.Format("2026CSE{0:000}", i + 1), cseNames[i], "CSE", "5", "CS501" });
            }
            for (int i = 0; i < 10; i++)
            {
                rows.Add(new[] { string.Format("2026ECE{0:000}", i + 1), eceNames[i], "ECE", "5", "EC502" });
            }
            for (int i = 0; i < 10; i++)
            {
                rows.Add(new[] { string.Format("2026ME{0:000}", i + 1), meNames[i], "ME", "5", "ME503" });
            }
            return rows;
        }

        private static List<List<string>> ParseCsvRows(string text)
        {
            var result = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;

            string clean = (text ?? "").TrimStart('\uFEFF');
            for (int i = 0; i < clean.Length; i++)
            {
                char ch = clean[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < clean.Length && clean[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(ch);
                    }
                }
                else
                {
                    if (ch == '"')
                    {
                        inQuotes = true;
                    }
                    else if (ch == ',')
                    {
                        row.Add(field.ToString().Trim());
                        field.Clear();
                    }
                    else if (ch == '\r' || ch == '\n')
                    {
                        if (ch == '\r' && i + 1 < clean.Length && clean[i + 1] == '\n') i++;
                        row.Add(field.ToString().Trim());
                        field.Clear();
                        if (row.Any(c => !string.IsNullOrWhiteSpace(c))) result.Add(row);
                        row = new List<string>();
                    }
                    else
                    {
                        field.Append(ch);
                    }
                }
            }
            row.Add(field.ToString().Trim());
            if (row.Any(c => !string.IsNullOrWhiteSpace(c))) result.Add(row);
            return result;
        }

        private static List<List<string>> ParseXlsxRows(byte[] bytes)
        {
            var result = new List<List<string>>();
            using (var ms = new MemoryStream(bytes))
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                var sharedStrings = new List<string>();
                var ssEntry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), "xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase));
                if (ssEntry != null)
                {
                    var ssDoc = new XmlDocument();
                    using (var s = ssEntry.Open()) ssDoc.Load(s);
                    var all = ssDoc.GetElementsByTagName("*");
                    foreach (XmlNode node in all)
                    {
                        if (node.LocalName == "si")
                        {
                            var textSb = new StringBuilder();
                            CollectXmlText(node, textSb);
                            sharedStrings.Add(textSb.ToString().Trim());
                        }
                    }
                }

                var sheetEntry = archive.Entries
                    .Where(e => e.FullName.Replace('\\', '/').StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (sheetEntry == null)
                {
                    throw new Exception("No worksheet found inside .xlsx archive.");
                }

                var doc = new XmlDocument();
                using (var s = sheetEntry.Open()) doc.Load(s);

                var rowNodes = doc.GetElementsByTagName("*");
                foreach (XmlNode rn in rowNodes)
                {
                    if (rn.LocalName != "row") continue;
                    var rowDict = new Dictionary<int, string>();
                    int nextCol = 0;
                    foreach (XmlNode cn in rn.ChildNodes)
                    {
                        if (cn.LocalName != "c") continue;
                        string rAttr = cn.Attributes != null && cn.Attributes["r"] != null ? cn.Attributes["r"].Value : "";
                        int colIdx = CellRefToColIndex(rAttr);
                        if (colIdx < 0) colIdx = nextCol;
                        nextCol = colIdx + 1;

                        string tAttr = cn.Attributes != null && cn.Attributes["t"] != null ? cn.Attributes["t"].Value : "";
                        string cellVal = "";
                        if (tAttr == "inlineStr")
                        {
                            foreach (XmlNode child in cn.ChildNodes)
                            {
                                if (child.LocalName == "is")
                                {
                                    var sb = new StringBuilder();
                                    CollectXmlText(child, sb);
                                    cellVal = sb.ToString();
                                    break;
                                }
                            }
                        }
                        else
                        {
                            foreach (XmlNode child in cn.ChildNodes)
                            {
                                if (child.LocalName == "v")
                                {
                                    cellVal = child.InnerText ?? "";
                                    break;
                                }
                            }
                            if (tAttr == "s")
                            {
                                int sIdx;
                                if (int.TryParse(cellVal, out sIdx) && sIdx >= 0 && sIdx < sharedStrings.Count)
                                {
                                    cellVal = sharedStrings[sIdx];
                                }
                            }
                        }
                        rowDict[colIdx] = (cellVal ?? "").Trim();
                    }
                    if (rowDict.Count > 0)
                    {
                        int maxCol = rowDict.Keys.Max();
                        var rowList = new List<string>();
                        for (int c = 0; c <= maxCol; c++)
                        {
                            string v;
                            rowList.Add(rowDict.TryGetValue(c, out v) ? v : "");
                        }
                        if (rowList.Any(x => !string.IsNullOrWhiteSpace(x))) result.Add(rowList);
                    }
                }
            }
            return result;
        }

        private static void CollectXmlText(XmlNode node, StringBuilder sb)
        {
            if (node == null) return;
            if (node.LocalName == "t")
            {
                sb.Append(node.InnerText ?? "");
                return;
            }
            foreach (XmlNode child in node.ChildNodes)
            {
                CollectXmlText(child, sb);
            }
        }

        private static List<List<string>> ParseSpreadsheetXmlRows(string xmlText)
        {
            var result = new List<List<string>>();
            var doc = new XmlDocument();
            doc.LoadXml(xmlText);
            var nodes = doc.GetElementsByTagName("*");
            foreach (XmlNode rn in nodes)
            {
                if (rn.LocalName != "Row") continue;
                var row = new List<string>();
                int colIdx = 0;
                foreach (XmlNode cn in rn.ChildNodes)
                {
                    if (cn.LocalName != "Cell") continue;
                    string idxAttr = "";
                    if (cn.Attributes != null)
                    {
                        foreach (XmlAttribute a in cn.Attributes)
                        {
                            if (a.LocalName == "Index") { idxAttr = a.Value; break; }
                        }
                    }
                    int targetIdx;
                    if (!string.IsNullOrEmpty(idxAttr) && int.TryParse(idxAttr, out targetIdx) && targetIdx > 0)
                    {
                        while (colIdx < targetIdx - 1) { row.Add(""); colIdx++; }
                    }
                    string val = "";
                    foreach (XmlNode dn in cn.ChildNodes)
                    {
                        if (dn.LocalName == "Data") { val = dn.InnerText ?? ""; break; }
                    }
                    row.Add(val.Trim());
                    colIdx++;
                }
                if (row.Any(x => !string.IsNullOrWhiteSpace(x))) result.Add(row);
            }
            return result;
        }

        private static string NormalizeHeaderKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = char.ToLowerInvariant(raw[i]);
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            }
            string k = sb.ToString();
            if (k == "rollno" || k == "rollnumber" || k == "studentid" || k == "id" || k == "roll") return "Roll_No";
            if (k == "studentname" || k == "name" || k == "fullname" || k == "candidatename") return "Student_Name";
            if (k == "branch" || k == "department" || k == "dept") return "Branch";
            if (k == "semester" || k == "sem") return "Semester";
            if (k == "subjectcode" || k == "subcode" || k == "coursecode" || k == "subject") return "Subject_Code";
            return raw.Trim();
        }

        private static Dictionary<string, object> ParseAndValidateStudents(string filename, byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length == 0)
            {
                return new Dictionary<string, object> { { "error", "Uploaded file is empty." } };
            }

            List<List<string>> table;
            string ext = Path.GetExtension(filename ?? "").ToLowerInvariant();
            bool isZip = rawBytes.Length >= 2 && rawBytes[0] == 0x50 && rawBytes[1] == 0x4B;
            bool isOle2 = rawBytes.Length >= 4 && rawBytes[0] == 0xD0 && rawBytes[1] == 0xCF && rawBytes[2] == 0x11 && rawBytes[3] == 0xE0;

            try
            {
                if (isZip || ext == ".xlsx")
                {
                    table = ParseXlsxRows(rawBytes);
                }
                else if (isOle2)
                {
                    return new Dictionary<string, object>
                    {
                        { "error", "Legacy binary .xls (Excel 97-2003) files require Excel COM. Please save/export as .xlsx or .csv and upload again." }
                    };
                }
                else
                {
                    string text = Encoding.UTF8.GetString(rawBytes);
                    if (text.IndexOf("<Workbook", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("<Row", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        table = ParseSpreadsheetXmlRows(text);
                    }
                    else
                    {
                        table = ParseCsvRows(text);
                    }
                }
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "error", "Could not read uploaded file: " + ex.Message } };
            }

            if (table == null || table.Count < 2)
            {
                return new Dictionary<string, object>
                {
                    { "error", "File must contain a header row and at least one student data row. Expected columns: Roll_No, Student_Name, Branch, Semester, Subject_Code." }
                };
            }

            var headers = table[0];
            var colMap = new Dictionary<string, int>();
            for (int i = 0; i < headers.Count; i++)
            {
                string canonical = NormalizeHeaderKey(headers[i]);
                if (!string.IsNullOrEmpty(canonical) && !colMap.ContainsKey(canonical))
                {
                    colMap[canonical] = i;
                }
            }

            string[] requiredCols = { "Roll_No", "Student_Name", "Branch", "Semester", "Subject_Code" };
            var missing = requiredCols.Where(c => !colMap.ContainsKey(c)).ToList();
            if (missing.Count > 0)
            {
                return new Dictionary<string, object>
                {
                    { "error", "Missing required column(s): " + string.Join(", ", missing) + ". Expected columns: Roll_No, Student_Name, Branch, Semester, Subject_Code." },
                    { "missing_columns", missing }
                };
            }

            var students = new List<StudentRecord>();
            var rowErrors = new List<string>();
            var seenRolls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int r = 1; r < table.Count; r++)
            {
                var row = table[r];
                int rowNum = r + 1;
                string roll = colMap["Roll_No"] < row.Count ? (row[colMap["Roll_No"]] ?? "").Trim() : "";
                string name = colMap["Student_Name"] < row.Count ? (row[colMap["Student_Name"]] ?? "").Trim() : "";
                string branch = colMap["Branch"] < row.Count ? (row[colMap["Branch"]] ?? "").Trim().ToUpperInvariant() : "";
                string sem = colMap["Semester"] < row.Count ? (row[colMap["Semester"]] ?? "").Trim() : "";
                string subj = colMap["Subject_Code"] < row.Count ? (row[colMap["Subject_Code"]] ?? "").Trim().ToUpperInvariant() : "";

                if (string.IsNullOrEmpty(roll) && string.IsNullOrEmpty(name) && string.IsNullOrEmpty(branch) && string.IsNullOrEmpty(sem) && string.IsNullOrEmpty(subj))
                {
                    continue;
                }

                if (string.IsNullOrEmpty(roll) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(branch) || string.IsNullOrEmpty(sem) || string.IsNullOrEmpty(subj))
                {
                    rowErrors.Add(string.Format("Row {0}: All 5 fields (Roll_No, Student_Name, Branch, Semester, Subject_Code) are required.", rowNum));
                    continue;
                }

                int prevRow;
                if (seenRolls.TryGetValue(roll, out prevRow))
                {
                    rowErrors.Add(string.Format("Duplicate Roll_No '{0}' in file (rows {1} and {2}).", roll, prevRow, rowNum));
                    continue;
                }
                seenRolls[roll] = rowNum;

                students.Add(new StudentRecord
                {
                    id = roll,
                    name = name,
                    branch = branch,
                    semester = sem,
                    subject_code = subj
                });
            }

            if (rowErrors.Count > 0)
            {
                return new Dictionary<string, object>
                {
                    { "error", rowErrors[0] + (rowErrors.Count > 1 ? string.Format(" (+{0} more validation error(s))", rowErrors.Count - 1) : "") },
                    { "details", rowErrors }
                };
            }

            if (students.Count == 0)
            {
                return new Dictionary<string, object> { { "error", "No valid student rows found in file." } };
            }

            return new Dictionary<string, object> { { "students", students } };
        }

        private static void ComputeHallDimensions(Dictionary<string, object> body, int defRows, int defCols, int defCap, int defBpr, out int outRows, out int outCols, out int outCap, out int outBpr)
        {
            int cap = GetInt(body, "total_capacity", 0);
            int bpr = GetInt(body, "benches_per_row", 0);
            int rows = GetInt(body, "rows", 0);
            int cols = GetInt(body, "columns", 0);

            if (cap > 0 && bpr > 0)
            {
                outCap = cap;
                outBpr = bpr;
                outCols = bpr;
                outRows = (cap + bpr - 1) / bpr;
            }
            else if (rows > 0 && cols > 0)
            {
                outRows = rows;
                outCols = cols;
                outBpr = bpr > 0 ? bpr : cols;
                outCap = cap > 0 ? cap : (rows * cols);
            }
            else if (cap > 0 && defBpr > 0)
            {
                outCap = cap;
                outBpr = defBpr;
                outCols = defBpr;
                outRows = (cap + defBpr - 1) / defBpr;
            }
            else
            {
                outRows = defRows;
                outCols = defCols;
                outCap = defCap;
                outBpr = defBpr;
            }
        }

        private static void ServeStatic(string path, SimpleResponse resp)
        {
            string rel = (path == "/" || string.IsNullOrEmpty(path)) ? "index.html" : path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.GetFullPath(Path.Combine(FrontendDir, rel));
            if (!fullPath.StartsWith(Path.GetFullPath(FrontendDir), StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            {
                WriteHttpResponse(resp, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("File not found"), null);
                return;
            }

            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            string mime = "application/octet-stream";
            if (ext == ".html") mime = "text/html; charset=utf-8";
            else if (ext == ".css") mime = "text/css; charset=utf-8";
            else if (ext == ".js") mime = "application/javascript; charset=utf-8";
            else if (ext == ".csv") mime = "text/csv; charset=utf-8";
            else if (ext == ".svg") mime = "image/svg+xml";
            else if (ext == ".png") mime = "image/png";

            byte[] content = File.ReadAllBytes(fullPath);
            WriteHttpResponse(resp, 200, mime, content, "Cache-Control: no-store\r\n");
        }

        private static SimpleRequest ParseHttpRequest(NetworkStream stream)
        {
            var ms = new MemoryStream();
            byte[] buf = new byte[4096];
            int headerEnd = -1;
            byte[] raw = null;
            while (true)
            {
                int read = stream.Read(buf, 0, buf.Length);
                if (read <= 0) break;
                ms.Write(buf, 0, read);
                raw = ms.ToArray();
                headerEnd = FindHeaderEnd(raw);
                if (headerEnd >= 0) break;
                if (raw.Length > 65536) break;
            }
            if (raw == null || headerEnd < 0) return null;

            string headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            string[] firstLine = lines[0].Split(' ');
            if (firstLine.Length < 2) return null;

            string method = firstLine[0].ToUpperInvariant();
            string rawTarget = firstLine[1];
            string path = rawTarget;
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawTarget.Substring(0, qIdx);
                string qs = rawTarget.Substring(qIdx + 1);
                foreach (var pair in qs.Split('&'))
                {
                    if (string.IsNullOrEmpty(pair)) continue;
                    string[] kv = pair.Split(new[] { '=' }, 2);
                    string k = Uri.UnescapeDataString(kv[0].Replace('+', ' '));
                    string v = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
                    query[k] = v;
                }
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    headers[lines[i].Substring(0, colon).Trim().ToLowerInvariant()] = lines[i].Substring(colon + 1).Trim();
                }
            }

            int contentLength = 0;
            string clStr;
            if (headers.TryGetValue("content-length", out clStr)) int.TryParse(clStr, out contentLength);

            int bodyOffset = headerEnd + 4;
            int alreadyHave = raw.Length - bodyOffset;
            while (alreadyHave < contentLength)
            {
                int read = stream.Read(buf, 0, Math.Min(buf.Length, contentLength - alreadyHave));
                if (read <= 0) break;
                ms.Write(buf, 0, read);
                alreadyHave += read;
            }

            byte[] allBytes = ms.ToArray();
            string body = "";
            if (contentLength > 0 && allBytes.Length >= bodyOffset)
            {
                int len = Math.Min(contentLength, allBytes.Length - bodyOffset);
                body = Encoding.UTF8.GetString(allBytes, bodyOffset, len);
            }

            return new SimpleRequest { HttpMethod = method, Path = path, Query = query, Headers = headers, Body = body };
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10) return i;
            }
            return -1;
        }

        private static void HandleClient(object state)
        {
            var client = (TcpClient)state;
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    var req = ParseHttpRequest(stream);
                    if (req == null) return;
                    var resp = new SimpleResponse { Stream = stream };
                    HandleRequest(req, resp);
                }
            }
            catch { }
        }

        private static void HandleRequest(SimpleRequest req, SimpleResponse resp)
        {
            string path = req.Path;
            string method = req.HttpMethod;

            try
            {
                if (method == "OPTIONS")
                {
                    WriteHttpResponse(resp, 204, "text/plain", new byte[0], null);
                    return;
                }

                if (!path.StartsWith("/api/"))
                {
                    ServeStatic(path, resp);
                    return;
                }

                lock (DbLock)
                {
                    if (method == "GET" && path == "/api/health")
                    {
                        SendJson(resp, 200, new { status = "ok", backend = "dotnet-central-db", app = "ExamFlow" });
                        return;
                    }

                    if (method == "GET" && path == "/api/students/template.xlsx")
                    {
                        string[] tplHeaders = { "Roll_No", "Student_Name", "Branch", "Semester", "Subject_Code" };
                        byte[] xlsxBytes = BuildXlsxBytes("Students_Template", tplHeaders, BuildSampleTemplateRows());
                        WriteHttpResponse(resp, 200,
                            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                            xlsxBytes,
                            "Content-Disposition: attachment; filename=\"sample_students.xlsx\"\r\n");
                        return;
                    }

                    if (method == "POST" && path == "/api/auth/login")
                    {
                        var body = ReadJsonBody(req);
                        string email = GetString(body, "email", "").Trim().ToLowerInvariant();
                        string password = GetString(body, "password", "");
                        var user = Store.users.FirstOrDefault(u => string.Equals(u.email, email, StringComparison.OrdinalIgnoreCase));
                        if (user == null || !VerifyPassword(password, user.password_hash))
                        {
                            SendJson(resp, 401, new { error = "Invalid email or password." });
                            return;
                        }
                        string token = NewToken();
                        Store.sessions.Add(new SessionRecord { token = token, user_id = user.id, created_at = DateTime.UtcNow.ToString("o") });
                        SaveDb();
                        SendJson(resp, 200, new { token = token, user = SanitizeUser(user) });
                        return;
                    }

                    if (method == "POST" && path == "/api/auth/register")
                    {
                        var body = ReadJsonBody(req);
                        string fullName = GetString(body, "full_name", "").Trim();
                        string email = GetString(body, "email", "").Trim().ToLowerInvariant();
                        string password = GetString(body, "password", "");
                        string role = GetString(body, "role", "staff").Trim().ToLowerInvariant();
                        string studentId = GetString(body, "student_id", "").Trim();
                        if (role != "admin" && role != "staff" && role != "student") role = "staff";

                        if (string.IsNullOrEmpty(fullName) || string.IsNullOrEmpty(email) || !email.Contains("@"))
                        {
                            SendJson(resp, 400, new { error = "Valid full name and email are required." });
                            return;
                        }
                        if (password.Length < 6)
                        {
                            SendJson(resp, 400, new { error = "Password must be at least 6 characters." });
                            return;
                        }
                        if (role == "student" && string.IsNullOrEmpty(studentId))
                        {
                            SendJson(resp, 400, new { error = "Student Roll / ID is required for student accounts." });
                            return;
                        }
                        if (Store.users.Any(u => string.Equals(u.email, email, StringComparison.OrdinalIgnoreCase)))
                        {
                            SendJson(resp, 409, new { error = "An account with this email already exists." });
                            return;
                        }

                        var newUser = new UserRecord
                        {
                            id = Store.nextUserId++,
                            full_name = fullName,
                            email = email,
                            role = role,
                            student_id = studentId,
                            password_hash = HashPassword(password, null),
                            created_at = DateTime.UtcNow.ToString("o")
                        };
                        Store.users.Add(newUser);
                        string token = NewToken();
                        Store.sessions.Add(new SessionRecord { token = token, user_id = newUser.id, created_at = DateTime.UtcNow.ToString("o") });
                        AddNotification("info", "New User Registered", string.Format("{0} ({1}) joined ExamFlow.", fullName, role), email);
                        SaveDb();
                        SendJson(resp, 201, new { token = token, user = SanitizeUser(newUser) });
                        return;
                    }

                    if (method == "POST" && path == "/api/auth/logout")
                    {
                        string token = ExtractToken(req);
                        if (!string.IsNullOrEmpty(token))
                        {
                            Store.sessions.RemoveAll(s => s.token == token);
                            SaveDb();
                        }
                        SendJson(resp, 200, new { logged_out = true });
                        return;
                    }

                    // Authenticated endpoints
                    var authUser = Authenticate(req, resp);
                    if (authUser == null) return;

                    if (method == "GET")
                    {
                        if (path == "/api/auth/me")
                        {
                            SendJson(resp, 200, new { user = SanitizeUser(authUser) });
                        }
                        else if (path == "/api/students")
                        {
                            if (authUser.role == "student")
                            {
                                string mySid = (authUser.student_id ?? "").Trim();
                                var mine = string.IsNullOrEmpty(mySid)
                                    ? new List<StudentRecord>()
                                    : Store.students.Where(s => string.Equals(s.id, mySid, StringComparison.OrdinalIgnoreCase)).ToList();
                                SendJson(resp, 200, new { students = mine });
                            }
                            else
                            {
                                var list = Store.students.OrderBy(s => s.branch).ThenBy(s => s.id).ToList();
                                SendJson(resp, 200, new { students = list });
                            }
                        }
                        else if (path == "/api/halls")
                        {
                            if (authUser.role == "student")
                            {
                                string mySid = (authUser.student_id ?? "").Trim();
                                var myHallIds = string.IsNullOrEmpty(mySid)
                                    ? new HashSet<int>()
                                    : new HashSet<int>(Store.allocations
                                        .Where(a => string.Equals(a.student_id, mySid, StringComparison.OrdinalIgnoreCase))
                                        .Select(a => a.hall_id));
                                var mine = Store.halls.Where(h => myHallIds.Contains(h.id)).OrderBy(h => h.room_number).ToList();
                                SendJson(resp, 200, new { halls = mine });
                            }
                            else
                            {
                                var list = Store.halls.OrderBy(h => h.room_number).ToList();
                                SendJson(resp, 200, new { halls = list });
                            }
                        }
                        else if (path == "/api/schedules")
                        {
                            var list = Store.schedules.OrderBy(s => s.exam_date).ThenBy(s => s.exam_time).ToList();
                            SendJson(resp, 200, new { schedules = list });
                        }
                        else if (path == "/api/allocations")
                        {
                            string sidStr;
                            req.Query.TryGetValue("schedule_id", out sidStr);
                            IEnumerable<AllocationRecord> query = Store.allocations;
                            if (authUser.role == "student")
                            {
                                string mySid = (authUser.student_id ?? "").Trim();
                                query = string.IsNullOrEmpty(mySid)
                                    ? Enumerable.Empty<AllocationRecord>()
                                    : query.Where(a => string.Equals(a.student_id, mySid, StringComparison.OrdinalIgnoreCase));
                            }
                            int sid;
                            if (!string.IsNullOrEmpty(sidStr) && int.TryParse(sidStr, out sid))
                            {
                                query = query.Where(a => a.schedule_id == sid);
                            }
                            var list = query.OrderBy(a => a.room_number).ThenBy(a => a.row_num).ThenBy(a => a.col_num).ToList();
                            SendJson(resp, 200, new { allocations = list });
                        }
                        else if (path == "/api/allocations/csv")
                        {
                            string sidStr;
                            req.Query.TryGetValue("schedule_id", out sidStr);
                            int sid;
                            if (string.IsNullOrEmpty(sidStr) || !int.TryParse(sidStr, out sid))
                            {
                                SendJson(resp, 400, new { error = "schedule_id query parameter is required." });
                                return;
                            }
                            IEnumerable<AllocationRecord> query = Store.allocations.Where(a => a.schedule_id == sid);
                            if (authUser.role == "student")
                            {
                                string mySid = (authUser.student_id ?? "").Trim();
                                query = string.IsNullOrEmpty(mySid)
                                    ? Enumerable.Empty<AllocationRecord>()
                                    : query.Where(a => string.Equals(a.student_id, mySid, StringComparison.OrdinalIgnoreCase));
                            }
                            var rows = query.OrderBy(a => a.room_number).ThenBy(a => a.row_num).ThenBy(a => a.col_num).ToList();
                            var sb = new StringBuilder();
                            sb.AppendLine("Room_No,Seat,Row,Column,Roll_No,Student_Name,Branch,Semester,Subject_Code");
                            foreach (var r in rows)
                            {
                                sb.AppendLine(string.Format("{0},{1},{2},{3},{4},{5},{6},{7},{8}",
                                    CsvEscape(r.room_number), CsvEscape(r.seat_label), r.row_num, r.col_num,
                                    CsvEscape(r.student_id), CsvEscape(r.student_name), CsvEscape(r.branch),
                                    CsvEscape(r.semester ?? ""), CsvEscape(r.subject_code ?? "")));
                            }
                            byte[] csvBytes = Encoding.UTF8.GetBytes(sb.ToString());
                            WriteHttpResponse(resp, 200, "text/csv; charset=utf-8", csvBytes,
                                string.Format("Content-Disposition: attachment; filename=\"examflow_seating_plan_{0}.csv\"\r\n", sid));
                        }
                        else if (path == "/api/allocations/xlsx")
                        {
                            string sidStr;
                            req.Query.TryGetValue("schedule_id", out sidStr);
                            int sid;
                            if (string.IsNullOrEmpty(sidStr) || !int.TryParse(sidStr, out sid))
                            {
                                SendJson(resp, 400, new { error = "schedule_id query parameter is required." });
                                return;
                            }
                            IEnumerable<AllocationRecord> query = Store.allocations.Where(a => a.schedule_id == sid);
                            if (authUser.role == "student")
                            {
                                string mySid = (authUser.student_id ?? "").Trim();
                                query = string.IsNullOrEmpty(mySid)
                                    ? Enumerable.Empty<AllocationRecord>()
                                    : query.Where(a => string.Equals(a.student_id, mySid, StringComparison.OrdinalIgnoreCase));
                            }
                            var rows = query.OrderBy(a => a.room_number).ThenBy(a => a.row_num).ThenBy(a => a.col_num).ToList();
                            string[] headers = { "Room_No", "Seat", "Row", "Column", "Roll_No", "Student_Name", "Branch", "Semester", "Subject_Code" };
                            var sheetRows = new List<string[]>();
                            foreach (var r in rows)
                            {
                                sheetRows.Add(new[]
                                {
                                    r.room_number ?? "",
                                    r.seat_label ?? "",
                                    r.row_num.ToString(),
                                    r.col_num.ToString(),
                                    r.student_id ?? "",
                                    r.student_name ?? "",
                                    r.branch ?? "",
                                    r.semester ?? "",
                                    r.subject_code ?? ""
                                });
                            }
                            byte[] xlsxBytes = BuildXlsxBytes("Seating_Chart", headers, sheetRows);
                            WriteHttpResponse(resp, 200,
                                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                                xlsxBytes,
                                string.Format("Content-Disposition: attachment; filename=\"examflow_seating_plan_{0}.xlsx\"\r\n", sid));
                        }
                        else if (path == "/api/conflicts")
                        {
                            if (authUser.role == "student") { SendJson(resp, 200, new { conflicts = new List<object>() }); }
                            else { SendJson(resp, 200, new { conflicts = AnalyzeConflicts() }); }
                        }
                        else if (path == "/api/notifications")
                        {
                            if (authUser.role == "student") { SendJson(resp, 200, new { notifications = new List<object>() }); }
                            else
                            {
                                var list = Store.notifications.OrderByDescending(n => n.id).Take(50).ToList();
                                SendJson(resp, 200, new { notifications = list });
                            }
                        }
                        else if (path == "/api/users")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Permission denied." }); return; }
                            SendJson(resp, 200, new { users = Store.users.Select(SanitizeUser).ToList() });
                        }
                        else if (path == "/api/backup")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Permission denied." }); return; }
                            SendJson(resp, 200, new
                            {
                                exported_at = DateTime.UtcNow.ToString("o"),
                                app = "ExamFlow",
                                students = Store.students,
                                halls = Store.halls,
                                schedules = Store.schedules,
                                allocations = Store.allocations
                            });
                        }
                        else
                        {
                            SendJson(resp, 404, new { error = "Endpoint not found" });
                        }
                    }
                    else if (method == "POST")
                    {
                        var body = ReadJsonBody(req);
                        if (path == "/api/students")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            string sid = GetString(body, "id", "").Trim();
                            string name = GetString(body, "name", "").Trim();
                            string branch = GetString(body, "branch", "").Trim().ToUpperInvariant();
                            string sem = GetString(body, "semester", "").Trim();
                            string subj = GetString(body, "subject_code", "").Trim().ToUpperInvariant();
                            bool allowUpdate = GetBool(body, "allow_update", false);
                            if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(branch))
                            {
                                SendJson(resp, 400, new { error = "Fields 'id', 'name', and 'branch' are required." });
                                return;
                            }
                            var existing = Store.students.FirstOrDefault(s => string.Equals(s.id, sid, StringComparison.OrdinalIgnoreCase));
                            if (existing != null)
                            {
                                if (!allowUpdate)
                                {
                                    SendJson(resp, 409, new { error = string.Format("Duplicate Roll_No '{0}' already exists.", sid) });
                                    return;
                                }
                                existing.name = name;
                                existing.branch = branch;
                                existing.semester = sem;
                                existing.subject_code = subj;
                            }
                            else
                            {
                                Store.students.Add(new StudentRecord { id = sid, name = name, branch = branch, semester = sem, subject_code = subj });
                            }
                            AddNotification("success", existing != null ? "Student Updated" : "Student Added", string.Format("{0} — {1} ({2})", sid, name, branch), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 201, new { student = new { id = sid, name = name, branch = branch, semester = sem, subject_code = subj }, updated = existing != null });
                        }
                        else if (path == "/api/students/bulk")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            object rawList;
                            if (!body.TryGetValue("students", out rawList) || !(rawList is System.Collections.IEnumerable))
                            {
                                SendJson(resp, 400, new { error = "Provide a non-empty 'students' list." });
                                return;
                            }
                            bool allowUpdate = GetBool(body, "allow_update", true);
                            int count = 0;
                            foreach (var itemObj in (System.Collections.IEnumerable)rawList)
                            {
                                var item = itemObj as Dictionary<string, object>;
                                if (item == null) continue;
                                string sid = GetString(item, "id", "").Trim();
                                string name = GetString(item, "name", "").Trim();
                                string branch = GetString(item, "branch", "").Trim().ToUpperInvariant();
                                string sem = GetString(item, "semester", "").Trim();
                                string subj = GetString(item, "subject_code", "").Trim().ToUpperInvariant();
                                if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(branch)) continue;
                                var existing = Store.students.FirstOrDefault(s => string.Equals(s.id, sid, StringComparison.OrdinalIgnoreCase));
                                if (existing != null)
                                {
                                    if (!allowUpdate)
                                    {
                                        SendJson(resp, 409, new { error = string.Format("Duplicate Roll_No '{0}' already exists.", sid) });
                                        return;
                                    }
                                    existing.name = name;
                                    existing.branch = branch;
                                    existing.semester = sem;
                                    existing.subject_code = subj;
                                }
                                else
                                {
                                    Store.students.Add(new StudentRecord { id = sid, name = name, branch = branch, semester = sem, subject_code = subj });
                                }
                                count++;
                            }
                            AddNotification("success", "CSV Import Complete", string.Format("Imported/updated {0} student records.", count), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 201, new { inserted = count });
                        }
                        else if (path == "/api/students/import-excel")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            string filename = GetString(body, "filename", "students.xlsx").Trim();
                            string b64 = GetString(body, "contentBase64", "").Trim();
                            bool allowUpdate = GetBool(body, "allow_update", false);
                            if (string.IsNullOrEmpty(b64))
                            {
                                SendJson(resp, 400, new { error = "No file data received." });
                                return;
                            }
                            int commaIdx = b64.IndexOf(',');
                            if (commaIdx >= 0 && b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                            {
                                b64 = b64.Substring(commaIdx + 1);
                            }
                            byte[] rawBytes;
                            try
                            {
                                rawBytes = Convert.FromBase64String(b64);
                            }
                            catch
                            {
                                SendJson(resp, 400, new { error = "Invalid base64 file content." });
                                return;
                            }

                            var parsed = ParseAndValidateStudents(filename, rawBytes);
                            if (parsed.ContainsKey("error"))
                            {
                                SendJson(resp, 400, parsed);
                                return;
                            }

                            var imported = (List<StudentRecord>)parsed["students"];
                            var dupInDb = new List<string>();
                            foreach (var s in imported)
                            {
                                if (Store.students.Any(ex => string.Equals(ex.id, s.id, StringComparison.OrdinalIgnoreCase)))
                                {
                                    dupInDb.Add(s.id);
                                }
                            }
                            if (dupInDb.Count > 0 && !allowUpdate)
                            {
                                string preview = string.Join(", ", dupInDb.Take(5));
                                SendJson(resp, 409, new
                                {
                                    error = string.Format("Duplicate Roll_No entry already exists in directory: {0}{1}. Enable 'Update existing duplicates' or remove duplicate Roll_No rows.", preview, dupInDb.Count > 5 ? string.Format(" (+{0} more)", dupInDb.Count - 5) : ""),
                                    duplicates = dupInDb
                                });
                                return;
                            }

                            int inserted = 0;
                            int updated = 0;
                            foreach (var s in imported)
                            {
                                var existing = Store.students.FirstOrDefault(ex => string.Equals(ex.id, s.id, StringComparison.OrdinalIgnoreCase));
                                if (existing != null)
                                {
                                    existing.name = s.name;
                                    existing.branch = s.branch;
                                    existing.semester = s.semester;
                                    existing.subject_code = s.subject_code;
                                    updated++;
                                }
                                else
                                {
                                    Store.students.Add(s);
                                    inserted++;
                                }
                            }
                            AddNotification("success", "Excel Student Import Complete", string.Format("Imported {0} new and updated {1} student(s) from {2}.", inserted, updated, filename), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 201, new { inserted = inserted, updated = updated, total_rows = imported.Count, students = imported });
                        }
                        else if (path == "/api/halls")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            string room = GetString(body, "room_number", "").Trim();
                            int rows, cols, cap, bpr;
                            ComputeHallDimensions(body, 0, 0, 0, 0, out rows, out cols, out cap, out bpr);
                            string status = GetString(body, "status", "available").Trim().ToLowerInvariant();
                            if (status != "available" && status != "maintenance") status = "available";
                            string roomType = GetString(body, "room_type", "Exam Hall").Trim();
                            if (string.IsNullOrEmpty(roomType)) roomType = "Exam Hall";
                            if (string.IsNullOrEmpty(room) || cap <= 0 || bpr <= 0 || rows <= 0 || cols <= 0)
                            {
                                SendJson(resp, 400, new { error = "Provide 'Room_No' and positive 'Total_Capacity' & 'Benches_Per_Row' (or Rows/Columns)." });
                                return;
                            }
                            if (Store.halls.Any(h => string.Equals(h.room_number, room, StringComparison.OrdinalIgnoreCase)))
                            {
                                SendJson(resp, 409, new { error = string.Format("Room '{0}' already exists.", room) });
                                return;
                            }
                            var hall = new HallRecord
                            {
                                id = Store.nextHallId++,
                                room_number = room,
                                rows = rows,
                                columns = cols,
                                benches_per_row = bpr,
                                total_capacity = cap,
                                status = status,
                                room_type = roomType
                            };
                            Store.halls.Add(hall);
                            AddNotification("success", "Exam Venue Added", string.Format("{0} ({1}, Capacity {2}, {3} benches/row)", room, roomType, cap, bpr), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 201, new { hall = hall });
                        }
                        else if (path == "/api/schedules")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            string examDate = GetString(body, "exam_date", "").Trim();
                            string examTime = GetString(body, "exam_time", "").Trim();
                            string subject = GetString(body, "subject", "").Trim();
                            string branch = GetString(body, "branch", "All Branches").Trim();
                            if (string.IsNullOrEmpty(branch)) branch = "All Branches";
                            string examType = GetString(body, "exam_type", "Theory").Trim();
                            if (examType != "Theory" && examType != "Lab" && examType != "Viva" && examType != "Competitive") examType = "Theory";
                            if (string.IsNullOrEmpty(examDate) || string.IsNullOrEmpty(examTime) || string.IsNullOrEmpty(subject))
                            {
                                SendJson(resp, 400, new { error = "Fields 'exam_date', 'exam_time', and 'subject' are required." });
                                return;
                            }
                            var sc = new ScheduleRecord
                            {
                                id = Store.nextScheduleId++,
                                exam_date = examDate,
                                exam_time = examTime,
                                subject = subject,
                                branch = branch,
                                exam_type = examType
                            };
                            Store.schedules.Add(sc);
                            AddNotification("success", "Exam Scheduled", string.Format("[{0}] {1} ({2}) on {3} at {4}", examType, subject, branch, examDate, examTime), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 201, new { schedule = sc });
                        }
                        else if (path == "/api/seed")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            string[] branches = { "CSE", "ECE", "ME", "CIVIL" };
                            string[] names = {
                                "Aarav Sharma", "Diya Patel", "Rohan Verma", "Ananya Nair",
                                "Kabir Singh", "Meera Iyer", "Vikram Rao", "Sneha Reddy",
                                "Aditya Joshi", "Pooja Kulkarni", "Arjun Mehta", "Neha Gupta",
                                "Siddharth Das", "Kavya Menon", "Nikhil Tiwari", "Riya Kapoor",
                                "Pranav Bansal", "Ishita Roy", "Karan Malhotra", "Tanvi Deshmukh"
                            };
                            for (int i = 0; i < 100; i++)
                            {
                                string br = branches[i % 4];
                                string sem = ((i % 4) + 3).ToString();
                                string subj = br == "CSE" ? "CS501" : (br == "ECE" ? "EC502" : (br == "ME" ? "ME503" : "CE504"));
                                string sid = string.Format("2026{0}{1:000}", br, i + 1);
                                string sname = i < names.Length ? names[i] : string.Format("Student {0:000}", i + 1);
                                var ex = Store.students.FirstOrDefault(s => s.id == sid);
                                if (ex != null) { ex.name = sname; ex.branch = br; ex.semester = sem; ex.subject_code = subj; }
                                else Store.students.Add(new StudentRecord { id = sid, name = sname, branch = br, semester = sem, subject_code = subj });
                            }
                            for (int h = 1; h <= 5; h++)
                            {
                                string rn = string.Format("Hall-{0}", 100 + h);
                                if (!Store.halls.Any(x => x.room_number == rn))
                                {
                                    Store.halls.Add(new HallRecord { id = Store.nextHallId++, room_number = rn, rows = 4, columns = 5, benches_per_row = 5, total_capacity = 20, status = "available", room_type = "Exam Hall" });
                                }
                            }
                            if (!Store.halls.Any(x => x.room_number == "Lab-201"))
                            {
                                Store.halls.Add(new HallRecord { id = Store.nextHallId++, room_number = "Lab-201", rows = 5, columns = 6, benches_per_row = 6, total_capacity = 30, status = "available", room_type = "Lab" });
                            }
                            if (!Store.halls.Any(x => x.room_number == "CBT-Center-202"))
                            {
                                Store.halls.Add(new HallRecord { id = Store.nextHallId++, room_number = "CBT-Center-202", rows = 5, columns = 6, benches_per_row = 6, total_capacity = 30, status = "available", room_type = "CBT Center" });
                            }
                            if (!Store.halls.Any(x => x.room_number == "Viva-301"))
                            {
                                Store.halls.Add(new HallRecord { id = Store.nextHallId++, room_number = "Viva-301", rows = 2, columns = 5, benches_per_row = 5, total_capacity = 10, status = "available", room_type = "Viva Room" });
                            }
                            if (Store.schedules.Count == 0)
                            {
                                Store.schedules.Add(new ScheduleRecord
                                {
                                    id = Store.nextScheduleId++,
                                    exam_date = "2026-12-20",
                                    exam_time = "09:30 AM",
                                    subject = "Engineering Mathematics",
                                    branch = "All Branches",
                                    exam_type = "Theory"
                                });
                                Store.schedules.Add(new ScheduleRecord
                                {
                                    id = Store.nextScheduleId++,
                                    exam_date = "2026-12-22",
                                    exam_time = "02:00 PM",
                                    subject = "Data Structures Lab",
                                    branch = "CSE",
                                    exam_type = "Lab"
                                });
                                Store.schedules.Add(new ScheduleRecord
                                {
                                    id = Store.nextScheduleId++,
                                    exam_date = "2026-12-24",
                                    exam_time = "10:00 AM",
                                    subject = "Major Project Viva",
                                    branch = "ECE",
                                    exam_type = "Viva"
                                });
                                Store.schedules.Add(new ScheduleRecord
                                {
                                    id = Store.nextScheduleId++,
                                    exam_date = "2026-12-27",
                                    exam_time = "09:00 AM",
                                    subject = "National Competitive Aptitude Test (GATE / JEE)",
                                    branch = "All Branches",
                                    exam_type = "Competitive"
                                });
                            }
                            AddNotification("info", "Demo Dataset Loaded", "100 candidates, 8 exam venues (170 seats), and Theory/Lab/Viva/Competitive schedules loaded.", authUser.full_name);
                            SaveDb();
                            SendJson(resp, 200, new { message = "Loaded 100 candidates, 8 venues (170 seats), and Theory/Lab/Viva/Competitive schedules." });
                        }
                        else if (path == "/api/allocate")
                        {
                            if (authUser.role != "admin" && authUser.role != "staff")
                            {
                                SendJson(resp, 403, new { error = "Admin or Staff role required." });
                                return;
                            }
                            int scheduleId = GetInt(body, "schedule_id", 0);
                            bool antiCheating = GetBool(body, "anti_cheating", true);
                            bool avoidDiagonal = GetBool(body, "avoid_diagonal", false);
                            var sc = Store.schedules.FirstOrDefault(s => s.id == scheduleId);
                            if (sc == null)
                            {
                                SendJson(resp, 404, new { error = "Schedule not found." });
                                return;
                            }

                            var eligible = FilterStudentsByBranch(Store.students, sc.branch);
                            var selectedHalls = Store.halls;
                            object rawHallIds;
                            if (body.TryGetValue("hall_ids", out rawHallIds) && rawHallIds is System.Collections.IEnumerable)
                            {
                                var allowedIds = new HashSet<int>();
                                foreach (var hidObj in (System.Collections.IEnumerable)rawHallIds)
                                {
                                    int hid;
                                    if (int.TryParse(Convert.ToString(hidObj), out hid)) allowedIds.Add(hid);
                                }
                                if (allowedIds.Count > 0)
                                {
                                    selectedHalls = Store.halls.Where(h => allowedIds.Contains(h.id)).ToList();
                                }
                            }

                            var result = AllocateSeats(eligible, selectedHalls, antiCheating, avoidDiagonal);
                            var allocs = (List<AllocationRecord>)result["allocations"];
                            var warnings = (List<string>)result["warnings"];

                            // Check hall double-booking for same date + time
                            var slotSchedules = Store.schedules.Where(x => x.id != scheduleId && x.exam_date == sc.exam_date && x.exam_time == sc.exam_time).ToList();
                            var selectedRoomSet = new HashSet<string>(selectedHalls.Select(h => h.room_number));
                            var doubleBooked = new List<string>();
                            foreach (var other in slotSchedules)
                            {
                                var otherRooms = Store.allocations.Where(a => a.schedule_id == other.id).Select(a => a.room_number).Distinct();
                                foreach (var r in otherRooms)
                                {
                                    if (selectedRoomSet.Contains(r))
                                    {
                                        doubleBooked.Add(string.Format("{0} (used by {1})", r, other.subject));
                                    }
                                }
                            }
                            if (doubleBooked.Count > 0)
                            {
                                warnings.Add("Hall conflict at same date/time: " + string.Join(", ", doubleBooked));
                            }

                            Store.allocations.RemoveAll(a => a.schedule_id == scheduleId);
                            foreach (var a in allocs)
                            {
                                a.id = Store.nextAllocationId++;
                                a.schedule_id = scheduleId;
                                Store.allocations.Add(a);
                            }

                            AddNotification(
                                warnings.Count > 0 ? "warning" : "success",
                                "Seating Plan Generated",
                                string.Format("{0}: seated {1}/{2} students.", sc.subject, allocs.Count, eligible.Count),
                                authUser.full_name
                            );
                            SaveDb();
                            SendJson(resp, 200, result);
                        }
                        else if (path == "/api/restore")
                        {
                            if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                            string raw = Json.Serialize(body);
                            var restored = Json.Deserialize<DatabaseStore>(raw);
                            Store.students = restored.students ?? new List<StudentRecord>();
                            Store.halls = restored.halls ?? new List<HallRecord>();
                            Store.schedules = restored.schedules ?? new List<ScheduleRecord>();
                            Store.allocations = restored.allocations ?? new List<AllocationRecord>();
                            Store.nextHallId = Store.halls.Any() ? Store.halls.Max(h => h.id) + 1 : 1;
                            Store.nextScheduleId = Store.schedules.Any() ? Store.schedules.Max(s => s.id) + 1 : 1;
                            Store.nextAllocationId = Store.allocations.Any() ? Store.allocations.Max(a => a.id) + 1 : 1;
                            AddNotification("info", "Database Backup Restored", string.Format("Restored {0} students, {1} halls, {2} schedules.", Store.students.Count, Store.halls.Count, Store.schedules.Count), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 200, new { restored = true });
                        }
                        else
                        {
                            SendJson(resp, 404, new { error = "Endpoint not found" });
                        }
                    }
                    else if (method == "PUT")
                    {
                        if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                        var body = ReadJsonBody(req);
                        string[] parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

                        if (parts.Length == 3 && parts[0] == "api" && parts[1] == "students")
                        {
                            string sid = Uri.UnescapeDataString(parts[2]);
                            var st = Store.students.FirstOrDefault(s => s.id == sid);
                            if (st == null) { SendJson(resp, 404, new { error = "Student not found." }); return; }
                            st.name = GetString(body, "name", st.name).Trim();
                            st.branch = GetString(body, "branch", st.branch).Trim().ToUpperInvariant();
                            st.semester = GetString(body, "semester", st.semester ?? "").Trim();
                            st.subject_code = GetString(body, "subject_code", st.subject_code ?? "").Trim().ToUpperInvariant();
                            SaveDb();
                            SendJson(resp, 200, new { student = st });
                        }
                        else if (parts.Length == 3 && parts[0] == "api" && parts[1] == "halls")
                        {
                            int hid = int.Parse(parts[2]);
                            var hall = Store.halls.FirstOrDefault(h => h.id == hid);
                            if (hall == null) { SendJson(resp, 404, new { error = "Hall not found." }); return; }
                            hall.room_number = GetString(body, "room_number", hall.room_number).Trim();
                            int outRows, outCols, outCap, outBpr;
                            ComputeHallDimensions(body, hall.rows, hall.columns, hall.total_capacity, hall.benches_per_row > 0 ? hall.benches_per_row : hall.columns, out outRows, out outCols, out outCap, out outBpr);
                            hall.rows = outRows;
                            hall.columns = outCols;
                            hall.benches_per_row = outBpr;
                            hall.total_capacity = outCap;
                            string st = GetString(body, "status", hall.status).Trim().ToLowerInvariant();
                            if (st == "available" || st == "maintenance") hall.status = st;
                            string rt = GetString(body, "room_type", hall.room_type ?? "Exam Hall").Trim();
                            if (!string.IsNullOrEmpty(rt)) hall.room_type = rt;
                            SaveDb();
                            SendJson(resp, 200, new { hall = hall });
                        }
                        else if (parts.Length == 3 && parts[0] == "api" && parts[1] == "schedules")
                        {
                            int scId = int.Parse(parts[2]);
                            var sc = Store.schedules.FirstOrDefault(s => s.id == scId);
                            if (sc == null) { SendJson(resp, 404, new { error = "Schedule not found." }); return; }
                            sc.exam_date = GetString(body, "exam_date", sc.exam_date).Trim();
                            sc.exam_time = GetString(body, "exam_time", sc.exam_time).Trim();
                            sc.subject = GetString(body, "subject", sc.subject).Trim();
                            sc.branch = GetString(body, "branch", sc.branch).Trim();
                            string et = GetString(body, "exam_type", sc.exam_type ?? "Theory").Trim();
                            if (et == "Theory" || et == "Lab" || et == "Viva" || et == "Competitive") sc.exam_type = et;
                            SaveDb();
                            SendJson(resp, 200, new { schedule = sc });
                        }
                        else if (parts.Length == 4 && parts[0] == "api" && parts[1] == "users" && parts[3] == "role")
                        {
                            int uid = int.Parse(parts[2]);
                            var target = Store.users.FirstOrDefault(u => u.id == uid);
                            if (target == null) { SendJson(resp, 404, new { error = "User not found." }); return; }
                            string role = GetString(body, "role", "").Trim().ToLowerInvariant();
                            if (role != "admin" && role != "staff" && role != "student")
                            {
                                SendJson(resp, 400, new { error = "Role must be admin, staff, or student." });
                                return;
                            }
                            target.role = role;
                            AddNotification("info", "User Role Updated", string.Format("{0} role changed to {1}.", target.email, role), authUser.full_name);
                            SaveDb();
                            SendJson(resp, 200, new { updated = true });
                        }
                        else
                        {
                            SendJson(resp, 404, new { error = "Endpoint not found" });
                        }
                    }
                    else if (method == "DELETE")
                    {
                        if (authUser.role != "admin") { SendJson(resp, 403, new { error = "Admin role required." }); return; }
                        string[] parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

                        if (parts.Length == 2 && parts[0] == "api" && parts[1] == "students")
                        {
                            Store.students.Clear();
                            Store.allocations.Clear();
                            AddNotification("warning", "All Students Cleared", "Student directory was cleared.", authUser.full_name);
                            SaveDb();
                            SendJson(resp, 200, new { deleted = "all" });
                        }
                        else if (parts.Length == 3 && parts[0] == "api" && parts[1] == "students")
                        {
                            string sid = Uri.UnescapeDataString(parts[2]);
                            Store.students.RemoveAll(s => s.id == sid);
                            Store.allocations.RemoveAll(a => a.student_id == sid);
                            SaveDb();
                            SendJson(resp, 200, new { deleted = sid });
                        }
                        else if (parts.Length == 3 && parts[0] == "api" && parts[1] == "halls")
                        {
                            int hid = int.Parse(parts[2]);
                            Store.halls.RemoveAll(h => h.id == hid);
                            Store.allocations.RemoveAll(a => a.hall_id == hid);
                            SaveDb();
                            SendJson(resp, 200, new { deleted = hid });
                        }
                        else if (parts.Length == 3 && parts[0] == "api" && parts[1] == "schedules")
                        {
                            int scId = int.Parse(parts[2]);
                            Store.schedules.RemoveAll(s => s.id == scId);
                            Store.allocations.RemoveAll(a => a.schedule_id == scId);
                            SaveDb();
                            SendJson(resp, 200, new { deleted = scId });
                        }
                        else if (parts.Length == 2 && parts[0] == "api" && parts[1] == "notifications")
                        {
                            Store.notifications.Clear();
                            SaveDb();
                            SendJson(resp, 200, new { cleared = true });
                        }
                        else if (parts.Length == 3 && parts[0] == "api" && parts[1] == "users")
                        {
                            int uid = int.Parse(parts[2]);
                            if (uid == authUser.id) { SendJson(resp, 400, new { error = "Cannot delete your own active account." }); return; }
                            Store.users.RemoveAll(u => u.id == uid);
                            Store.sessions.RemoveAll(s => s.user_id == uid);
                            SaveDb();
                            SendJson(resp, 200, new { deleted = uid });
                        }
                        else
                        {
                            SendJson(resp, 404, new { error = "Endpoint not found" });
                        }
                    }
                    else
                    {
                        SendJson(resp, 405, new { error = "Method not allowed" });
                    }
                }
            }
            catch (Exception ex)
            {
                try { SendJson(resp, 500, new { error = ex.Message }); } catch { }
            }
        }
    }
}
