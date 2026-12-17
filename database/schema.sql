-- Safe to re-run: drops existing tables first
DROP TABLE IF EXISTS FaultInjection;
DROP TABLE IF EXISTS Enrollments;
DROP TABLE IF EXISTS RegistrationItems;
DROP TABLE IF EXISTS RegistrationRequests;
DROP TABLE IF EXISTS AcademicHistory;
DROP TABLE IF EXISTS SectionSchedule;
DROP TABLE IF EXISTS CourseSections;
DROP TABLE IF EXISTS CoursePrerequisites;
DROP TABLE IF EXISTS Courses;
DROP TABLE IF EXISTS Students;
DROP TABLE IF EXISTS SystemSettings;

-- Global settings, e.g. which semester is currently open for registration
CREATE TABLE SystemSettings (
    SettingKey   NVARCHAR(50)  NOT NULL PRIMARY KEY,
    SettingValue NVARCHAR(200) NOT NULL
);

-- Students: eligibility, tuition status and credit limit
CREATE TABLE Students (
    StudentId     NVARCHAR(20)  NOT NULL PRIMARY KEY,
    FullName      NVARCHAR(100) NOT NULL,
    Status        NVARCHAR(20)  NOT NULL
        CONSTRAINT CK_Students_Status CHECK (Status IN ('ACTIVE', 'INACTIVE', 'SUSPENDED', 'GRADUATED')),
    TuitionStatus NVARCHAR(20)  NOT NULL
        CONSTRAINT CK_Students_Tuition CHECK (TuitionStatus IN ('PAID', 'OUTSTANDING')),
    MaxCredits    INT           NOT NULL
        CONSTRAINT CK_Students_MaxCredits CHECK (MaxCredits > 0)
);

-- Course catalogue
CREATE TABLE Courses (
    CourseId   NVARCHAR(20)  NOT NULL PRIMARY KEY,
    CourseName NVARCHAR(100) NOT NULL,
    Credits    INT           NOT NULL
        CONSTRAINT CK_Courses_Credits CHECK (Credits > 0)
);

-- Prerequisites: CourseId requires PrerequisiteCourseId to be PASSED first
CREATE TABLE CoursePrerequisites (
    CourseId             NVARCHAR(20) NOT NULL
        CONSTRAINT FK_Prereq_Course REFERENCES Courses (CourseId),
    PrerequisiteCourseId NVARCHAR(20) NOT NULL
        CONSTRAINT FK_Prereq_Required REFERENCES Courses (CourseId),
    CONSTRAINT PK_CoursePrerequisites PRIMARY KEY (CourseId, PrerequisiteCourseId),
    CONSTRAINT CK_Prereq_NotSelf CHECK (CourseId <> PrerequisiteCourseId)
);

-- Sections offered in a semester.
-- EnrolledCount is STORED (not calculated) so a seat can be taken with one
-- atomic UPDATE ... WHERE EnrolledCount < MaxCapacity (last-seat safety).
-- The CHECK constraint is a second safety net: capacity can never be exceeded.
CREATE TABLE CourseSections (
    CourseId      NVARCHAR(20) NOT NULL
        CONSTRAINT FK_Sections_Course REFERENCES Courses (CourseId),
    SectionId     NVARCHAR(10) NOT NULL,
    Semester      NVARCHAR(20) NOT NULL,
    MaxCapacity   INT          NOT NULL
        CONSTRAINT CK_Sections_MaxCapacity CHECK (MaxCapacity > 0),
    EnrolledCount INT          NOT NULL
        CONSTRAINT DF_Sections_EnrolledCount DEFAULT 0,
    CONSTRAINT PK_CourseSections PRIMARY KEY (CourseId, SectionId, Semester),
    CONSTRAINT CK_Sections_Capacity CHECK (EnrolledCount >= 0 AND EnrolledCount <= MaxCapacity)
);

-- Timetable: a section can meet more than once a week, so one row per meeting
CREATE TABLE SectionSchedule (
    ScheduleId INT IDENTITY(1, 1) NOT NULL PRIMARY KEY,
    CourseId   NVARCHAR(20) NOT NULL,
    SectionId  NVARCHAR(10) NOT NULL,
    Semester   NVARCHAR(20) NOT NULL,
    MeetingDay CHAR(3)      NOT NULL
        CONSTRAINT CK_Schedule_Day CHECK (MeetingDay IN ('MON', 'TUE', 'WED', 'THU', 'FRI', 'SAT', 'SUN')),
    StartTime  TIME(0)      NOT NULL,
    EndTime    TIME(0)      NOT NULL,
    CONSTRAINT FK_Schedule_Section FOREIGN KEY (CourseId, SectionId, Semester)
        REFERENCES CourseSections (CourseId, SectionId, Semester),
    CONSTRAINT CK_Schedule_Times CHECK (StartTime < EndTime)
);

-- Academic history: only CompletionStatus = 'PASSED' satisfies a prerequisite
CREATE TABLE AcademicHistory (
    StudentId        NVARCHAR(20) NOT NULL
        CONSTRAINT FK_History_Student REFERENCES Students (StudentId),
    CourseId         NVARCHAR(20) NOT NULL
        CONSTRAINT FK_History_Course REFERENCES Courses (CourseId),
    Semester         NVARCHAR(20) NOT NULL,
    CompletionStatus NVARCHAR(20) NOT NULL
        CONSTRAINT CK_History_Status CHECK (CompletionStatus IN ('PASSED', 'FAILED', 'WITHDRAWN')),
    CONSTRAINT PK_AcademicHistory PRIMARY KEY (StudentId, CourseId, Semester)
);

-- One row per uploaded registration file.
-- RegistrationId is the PRIMARY KEY, which is what makes duplicate requests detectable.
-- No foreign key on StudentId on purpose: requests from unknown students are stored too (as REJECTED).
CREATE TABLE RegistrationRequests (
    RegistrationId     NVARCHAR(50)  NOT NULL PRIMARY KEY,
    StudentId          NVARCHAR(20)  NULL,
    Semester           NVARCHAR(20)  NULL,
    Status             NVARCHAR(30)  NOT NULL
        CONSTRAINT CK_Requests_Status CHECK (Status IN ('PROCESSING', 'APPROVED', 'PARTIALLY_APPROVED', 'REJECTED', 'FAILED')),
    RejectionReason    NVARCHAR(200) NULL,
    NotificationStatus NVARCHAR(20)  NOT NULL
        CONSTRAINT DF_Requests_Notification DEFAULT 'PENDING'
        CONSTRAINT CK_Requests_Notification CHECK (NotificationStatus IN ('PENDING', 'SENT', 'FAILED')),
    SourceFile         NVARCHAR(300) NULL,
    WorkflowRunId      NVARCHAR(100) NULL,
    ReceivedAt         DATETIME2(0)  NOT NULL
        CONSTRAINT DF_Requests_ReceivedAt DEFAULT SYSUTCDATETIME(),
    ProcessedAt        DATETIME2(0)  NULL
);

CREATE INDEX IX_Requests_Semester_Status ON RegistrationRequests (Semester, Status);

-- One row per requested course: the per-course decision and the reason if rejected
CREATE TABLE RegistrationItems (
    RegistrationId  NVARCHAR(50) NOT NULL
        CONSTRAINT FK_Items_Request REFERENCES RegistrationRequests (RegistrationId),
    ItemNo          INT          NOT NULL,   -- position in the request (1 = first listed = highest priority)
    CourseId        NVARCHAR(20) NOT NULL,
    SectionId       NVARCHAR(10) NOT NULL,
    Status          NVARCHAR(20) NOT NULL
        CONSTRAINT CK_Items_Status CHECK (Status IN ('APPROVED', 'REJECTED')),
    RejectionReason NVARCHAR(50) NULL,
    CONSTRAINT PK_RegistrationItems PRIMARY KEY (RegistrationId, ItemNo)
);

-- Actual enrolments.
-- UNIQUE (StudentId, CourseId, Semester) blocks double enrolment in a course,
-- including a second section of the same course and a duplicate request with a new RegistrationId.
CREATE TABLE Enrollments (
    EnrollmentId   INT IDENTITY(1, 1) NOT NULL PRIMARY KEY,
    StudentId      NVARCHAR(20) NOT NULL
        CONSTRAINT FK_Enrollments_Student REFERENCES Students (StudentId),
    CourseId       NVARCHAR(20) NOT NULL,
    SectionId      NVARCHAR(10) NOT NULL,
    Semester       NVARCHAR(20) NOT NULL,
    RegistrationId NVARCHAR(50) NULL         -- NULL for enrolments created by the seed script
        CONSTRAINT FK_Enrollments_Request REFERENCES RegistrationRequests (RegistrationId),
    EnrolledAt     DATETIME2(0) NOT NULL
        CONSTRAINT DF_Enrollments_EnrolledAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_Enrollments_Section FOREIGN KEY (CourseId, SectionId, Semester)
        REFERENCES CourseSections (CourseId, SectionId, Semester),
    CONSTRAINT UQ_Enrollments_StudentCourse UNIQUE (StudentId, CourseId, Semester)
);

CREATE INDEX IX_Enrollments_Section ON Enrollments (CourseId, SectionId, Semester);

-- TEST ONLY: lets T9/T10 simulate failures from the database instead of changing code.
-- A function checks this table; if a row matches, it throws a temporary or permanent
-- error and decrements RemainingFailures (so a TRANSIENT fault with 2 failures
-- fails twice, then succeeds on the 3rd retry).
CREATE TABLE FaultInjection (
    RegistrationId    NVARCHAR(50) NOT NULL,
    OperationName     NVARCHAR(50) NOT NULL,
    FaultType         NVARCHAR(20) NOT NULL
        CONSTRAINT CK_Fault_Type CHECK (FaultType IN ('TRANSIENT', 'PERMANENT')),
    RemainingFailures INT          NOT NULL
        CONSTRAINT DF_Fault_Remaining DEFAULT 1,
    CONSTRAINT PK_FaultInjection PRIMARY KEY (RegistrationId, OperationName)
);
