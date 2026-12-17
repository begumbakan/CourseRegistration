-- Quick check after running schema.sql and seed.sql
SELECT 'Students' AS TableName, COUNT(*) AS Row_Count FROM Students
UNION ALL SELECT 'Courses',             COUNT(*) FROM Courses
UNION ALL SELECT 'CoursePrerequisites', COUNT(*) FROM CoursePrerequisites
UNION ALL SELECT 'CourseSections',      COUNT(*) FROM CourseSections
UNION ALL SELECT 'SectionSchedule',     COUNT(*) FROM SectionSchedule
UNION ALL SELECT 'AcademicHistory',     COUNT(*) FROM AcademicHistory
UNION ALL SELECT 'Enrollments',         COUNT(*) FROM Enrollments;

-- Stored EnrolledCount must equal the real number of enrolments (expect 0 rows)
SELECT s.CourseId, s.SectionId, s.EnrolledCount, COUNT(e.EnrollmentId) AS ActualEnrolments
FROM CourseSections s
LEFT JOIN Enrollments e
       ON e.CourseId = s.CourseId AND e.SectionId = s.SectionId AND e.Semester = s.Semester
GROUP BY s.CourseId, s.SectionId, s.EnrolledCount
HAVING s.EnrolledCount <> COUNT(e.EnrollmentId);
