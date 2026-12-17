-- Sample data (ALL FICTIONAL)
-- Run AFTER schema.sql
 
INSERT INTO SystemSettings (SettingKey, SettingValue) VALUES
('ActiveSemester', '2026-FALL');
 
-- Courses
INSERT INTO Courses (CourseId, CourseName, Credits) VALUES
('SE1001', N'Introduction to Programming',      4),
('SE2001', N'Data Structures',                  4),
('SE3301', N'Database Systems',                 3),
('SE3355', N'Web Application Development',      3),
('SE4402', N'Software Quality Assurance',       3),
('SE4420', N'Mobile Application Development',   3),
('SE4458', N'Software for Large Scale Systems', 3),
('SE4471', N'Distributed Systems',              4),
('SE4480', N'Machine Learning Applications',    3),
('SE4490', N'Cloud Computing',                  4),
('SE4001', N'Engineering Seminar',              1);
 
-- Prerequisites (course -> required course)
INSERT INTO CoursePrerequisites (CourseId, PrerequisiteCourseId) VALUES
('SE2001', 'SE1001'),
('SE3301', 'SE2001'),
('SE3355', 'SE2001'),
('SE4402', 'SE2001'),
('SE4420', 'SE3355'),
('SE4458', 'SE3301'),
('SE4471', 'SE2001'),
('SE4480', 'SE2001'),
('SE4490', 'SE3301');
 

-- Sections for 2026-FALL
-- SE4420-01 is FULL (2/2)  -> T5
-- SE4471-01 has 1 seat taken by STU-106 (existing enrolment for T7)
-- SE4480-01 has capacity 1  -> "last seat" race demo (architecture question 5)
INSERT INTO CourseSections (CourseId, SectionId, Semester, MaxCapacity, EnrolledCount) VALUES
('SE2001', '01', '2026-FALL', 40, 0),
('SE3301', '01', '2026-FALL', 40, 0),
('SE3355', '02', '2026-FALL', 35, 0),
('SE4402', '01', '2026-FALL', 30, 0),
('SE4402', '02', '2026-FALL', 30, 0),
('SE4420', '01', '2026-FALL',  2, 2),
('SE4458', '01', '2026-FALL', 40, 0),
('SE4458', '02', '2026-FALL', 40, 0),
('SE4471', '01', '2026-FALL', 30, 1),
('SE4480', '01', '2026-FALL',  1, 0),
('SE4490', '01', '2026-FALL', 30, 0),
('SE4001', '01', '2026-FALL', 50, 0);
 
-- Timetable
-- SE4458-01 MON 09-12 and SE4490-01 MON 10-13 overlap   -> T7 (inside one request)
-- SE4471-01 THU 09-12 and SE4402-02 THU 11-14 overlap   -> T7 (with existing enrolment)
INSERT INTO SectionSchedule (CourseId, SectionId, Semester, MeetingDay, StartTime, EndTime) VALUES
('SE2001', '01', '2026-FALL', 'WED', '09:00', '12:00'),
('SE3301', '01', '2026-FALL', 'TUE', '13:00', '16:00'),
('SE3355', '02', '2026-FALL', 'TUE', '09:00', '12:00'),
('SE4402', '01', '2026-FALL', 'THU', '13:00', '16:00'),
('SE4402', '02', '2026-FALL', 'THU', '11:00', '14:00'),
('SE4420', '01', '2026-FALL', 'FRI', '09:00', '12:00'),
('SE4458', '01', '2026-FALL', 'MON', '09:00', '12:00'),
('SE4458', '02', '2026-FALL', 'WED', '13:00', '16:00'),
('SE4471', '01', '2026-FALL', 'THU', '09:00', '12:00'),
('SE4480', '01', '2026-FALL', 'WED', '16:00', '19:00'),
('SE4490', '01', '2026-FALL', 'MON', '10:00', '13:00'),
('SE4001', '01', '2026-FALL', 'FRI', '14:00', '15:00');
 

-- Students (fictional). The comment says which test each one is for.
INSERT INTO Students (StudentId, FullName, Status, TuitionStatus, MaxCredits) VALUES
('STU-101', N'Ayşe Demir',    'ACTIVE',   'PAID',        21),  -- T1, T11, T12: everything valid
('STU-102', N'Mehmet Kaya',   'INACTIVE', 'PAID',        21),  -- T2: inactive student
('STU-103', N'Zeynep Yılmaz', 'ACTIVE',   'OUTSTANDING', 21),  -- T3: unpaid tuition
('STU-104', N'Can Öztürk',    'ACTIVE',   'PAID',        21),  -- T4: failed SE3301, so no SE4458
('STU-105', N'Elif Şahin',    'ACTIVE',   'PAID',        21),  -- T5: asks for the full section
('STU-106', N'Burak Aydın',   'ACTIVE',   'PAID',        21),  -- T7: timetable conflicts
('STU-107', N'Deniz Arslan',  'ACTIVE',   'PAID',        10),  -- T8: low credit limit (10)
('STU-108', N'Ece Koç',       'ACTIVE',   'PAID',        21),  -- T9: temporary failure
('STU-109', N'Mert Polat',    'ACTIVE',   'PAID',        21),  -- T10: permanent failure
('STU-110', N'Kerem Çelik',   'ACTIVE',   'PAID',        21),  -- T6: one request, four outcomes
('STU-111', N'Selin Acar',    'ACTIVE',   'PAID',        21),  -- last-seat race (with STU-112)
('STU-112', N'Emre Doğan',    'ACTIVE',   'PAID',        21),  -- last-seat race (with STU-111)
('STU-120', N'Ali Yıldız',    'ACTIVE',   'PAID',        21),  -- fills SE4420-01
('STU-121', N'Fatma Kurt',    'ACTIVE',   'PAID',        21);  -- fills SE4420-01
-- STU-999 deliberately does NOT exist -> T2 variant: unknown student
 
-- Academic history
INSERT INTO AcademicHistory (StudentId, CourseId, Semester, CompletionStatus) VALUES
-- STU-101: ready for SE4458, SE3355, SE4402
('STU-101', 'SE1001', '2024-FALL',   'PASSED'),
('STU-101', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-101', 'SE3301', '2025-FALL',   'PASSED'),
-- STU-102 / STU-103: history is irrelevant, they are rejected before course checks
('STU-102', 'SE1001', '2024-FALL',   'PASSED'),
('STU-103', 'SE1001', '2024-FALL',   'PASSED'),
-- STU-104: FAILED SE3301 -> SE4458 prerequisite not met
('STU-104', 'SE1001', '2024-FALL',   'PASSED'),
('STU-104', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-104', 'SE3301', '2025-FALL',   'FAILED'),
-- STU-105: has SE3355, so SE4420 is rejected only because it is full
('STU-105', 'SE1001', '2024-FALL',   'PASSED'),
('STU-105', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-105', 'SE3301', '2025-FALL',   'PASSED'),
('STU-105', 'SE3355', '2025-FALL',   'PASSED'),
-- STU-106
('STU-106', 'SE1001', '2024-FALL',   'PASSED'),
('STU-106', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-106', 'SE3301', '2025-FALL',   'PASSED'),
-- STU-107
('STU-107', 'SE1001', '2024-FALL',   'PASSED'),
('STU-107', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-107', 'SE3301', '2025-FALL',   'PASSED'),
-- STU-108 / STU-109
('STU-108', 'SE1001', '2024-FALL',   'PASSED'),
('STU-108', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-108', 'SE3301', '2025-FALL',   'PASSED'),
('STU-109', 'SE1001', '2024-FALL',   'PASSED'),
('STU-109', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-109', 'SE3301', '2025-FALL',   'PASSED'),
-- STU-110: passed SE3355 already, failed SE3301
('STU-110', 'SE1001', '2024-FALL',   'PASSED'),
('STU-110', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-110', 'SE3355', '2025-FALL',   'PASSED'),
('STU-110', 'SE3301', '2025-FALL',   'FAILED'),
-- STU-111 / STU-112
('STU-111', 'SE1001', '2024-FALL',   'PASSED'),
('STU-111', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-112', 'SE1001', '2024-FALL',   'PASSED'),
('STU-112', 'SE2001', '2025-SPRING', 'PASSED'),
-- STU-120 / STU-121
('STU-120', 'SE1001', '2024-FALL',   'PASSED'),
('STU-120', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-120', 'SE3355', '2025-FALL',   'PASSED'),
('STU-121', 'SE1001', '2024-FALL',   'PASSED'),
('STU-121', 'SE2001', '2025-SPRING', 'PASSED'),
('STU-121', 'SE3355', '2025-FALL',   'PASSED');
 
-- Existing enrolments (must match EnrolledCount above)
INSERT INTO Enrollments (StudentId, CourseId, SectionId, Semester, RegistrationId) VALUES
('STU-120', 'SE4420', '01', '2026-FALL', NULL),
('STU-121', 'SE4420', '01', '2026-FALL', NULL),
('STU-106', 'SE4471', '01', '2026-FALL', NULL);
 
