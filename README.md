# Serverless University Course Registration System

SE 4458 – Assignment 3
**Begüm Bakan**

In this project I built a course registration system that runs without any server to manage. A student's request is uploaded as a JSON file. The system checks it against the database, approves or rejects each course, updates the seats and writes a notification. A second workflow creates a summary report every five minutes.

**Contents:** [Azure and AWS](#azure-services-used-instead-of-aws) · [Architecture](#architecture) · [Workflows](#workflows) · [Database](#database) · [Assumptions and decisions](#business-assumptions-and-design-decisions) · [Deployment](#deployment-and-configuration) · [Tests](#tests) · [Monitoring](#monitoring) · [Architecture questions](#architecture-and-scalability-questions) · [Cost analysis](#cost-analysis) · [Known limitations](#known-limitations)

## Azure services used instead of AWS

I built this project on Azure because I already had Azure for Students credit. This table shows what I used for each AWS service in the assignment.

| Assignment requirement (AWS) | Used in this project (Azure) |
|---|---|
| AWS Lambda | Azure Functions, C# on .NET 10, Flex Consumption plan |
| Step Functions | Azure Logic Apps, Consumption plan |
| – Choice state | Condition (`If`) |
| – Parallel state | Scope with two actions that start together |
| – Map state | `For each` loop, iterations run in parallel |
| – Retry | Retry policy on every function call |
| – Catch | Scope that runs only after `Failed` or `TimedOut` |
| – Succeed / Fail states | `Terminate` action |
| – Amazon States Language | Workflow Definition Language (JSON) |
| Amazon S3 | Blob Storage |
| EventBridge rule | Event Grid subscription with filters |
| EventBridge Scheduler | Recurrence trigger |
| Amazon RDS | Azure SQL Database |
| CloudWatch | Logic Apps run history and Application Insights |
| Amazon SQS (question 4) | Azure Service Bus queue |

## Architecture

![Architecture diagram](docs/architecture.png)

1. A registration file is uploaded to the `incoming` container.
2. Event Grid sees the new file and starts the registration workflow.
3. The workflow calls the functions, which read and update Azure SQL.
4. The student notification is written to the `notifications` container.
5. Separately, the reporting workflow runs every five minutes and saves a report to the `reports` container.

I kept the business rules in the functions and the data in the database. The Logic Apps only decide which step comes next.

### Repository

| Folder | Content |
|---|---|
| `functions/` | Source code of the nine functions |
| `workflow/` | `registration.json` and `reporting.json`, the two workflow definitions |
| `infra/` | Event Grid subscription (event rule and filters) |
| `database/` | Schema, sample data and test scripts |
| `samples/` | Registration files and the script that uploads them |
| `docs/` | Test results, design decisions, diagram and screenshots |

The schedule is the `Every_5_minutes` trigger in `workflow/reporting.json`.

### Functions

| Function | Responsibility |
|---|---|
| `ParseRequest` | Reads the uploaded file, validates it, detects duplicates and records the request |
| `CheckEligibility` | Checks that the student exists and is active |
| `CheckTuition` | Checks that tuition is paid |
| `EvaluateCourse` | Checks one course: section, history, prerequisites and capacity |
| `ResolveConflicts` | Checks all courses together: timetable and credit limit |
| `CommitRegistration` | Saves the result and takes the seats in one transaction |
| `SendNotification` | Writes the simulated notification |
| `MarkFailed` | Records a failure in the database |
| `BuildReport` | Builds and stores the summary report |

## Workflows

### Registration workflow

```
File uploaded
  -> ParseRequest
  -> Duplicate?  yes -> stop, nothing is changed
  -> Valid?      no  -> CommitRegistration (reject the request)
  -> CheckEligibility and CheckTuition (parallel)
  -> Both passed? no -> CommitRegistration (reject the request)
  -> For each course: EvaluateCourse (parallel)
  -> ResolveConflicts
  -> CommitRegistration
SendNotification

If processing fails      -> MarkFailed -> run ends as Failed
If the notification fails -> MarkFailed (notification only), registration is kept
```

**Event filter.** Only new `.json` files in the `incoming` container start the workflow. Notifications and reports go to other containers, so the workflow cannot trigger itself in a loop.

**Errors.** A rejected course is not an error, it is a normal result. For real technical errors I used two groups:

| Type | Example | HTTP status | Handling |
|---|---|---|---|
| Temporary | Database waking up, timeout, deadlock | 503 | Up to 3 retries with increasing waits (5 seconds to 1 minute) |
| Permanent | Missing file, invalid configuration | 422 | No retry, goes straight to the catch scope |

I first planned to start the retries after 2 seconds, but Logic Apps does not allow less than 5, so I changed it.

This is a finished run. The check marks show the path it took, the grey symbols are steps that were not needed.

<img src="docs/screenshots/registration-workflow-full.png" alt="Finished run of the registration workflow" width="420">

The Event Grid subscription with its filters:

![Event Grid subscription](docs/screenshots/event-grid-subscription.png)

### Reporting workflow

```
Every 5 minutes -> BuildReport -> Data consistent?  no -> run ends as Failed
```

The report contains the number of processed, approved, partially approved and rejected requests, the enrolled students, remaining seats and occupancy of every section, the full sections, and the generation time. I also added a check that compares the stored seat counts with the real enrolments. If they are different, the run fails, so I would notice the problem.

The workflow runs by itself. I turned the schedule off between 11:09 and 11:29.

![Automatic runs of the reporting workflow](docs/screenshots/reporting-run-history.png)

A generated report:

![Generated report](docs/screenshots/report-content.png)

## Database

| Table | Content |
|---|---|
| `Students` | Name, status, tuition status, maximum credits |
| `Courses`, `CoursePrerequisites` | Course catalogue and required courses |
| `CourseSections`, `SectionSchedule` | Capacity, enrolled count and meeting times per semester |
| `AcademicHistory` | Passed, failed and withdrawn courses |
| `RegistrationRequests` | One row per request, with status and processing time |
| `RegistrationItems` | One row per requested course, with the rejection reason |
| `Enrollments` | Actual enrolments |
| `SystemSettings` | The active semester |
| `FaultInjection` | Test only: simulates failures for T9, T10 and E1 |

I put three rules directly into the database, so a bug in my code cannot break them:

- `EnrolledCount` can never be higher than `MaxCapacity` (check constraint).
- A student cannot be enrolled in the same course twice in a semester (unique constraint).
- A registration ID can exist only once (primary key).

**Stored or calculated?** I store the number of taken seats, because then I can take a seat with a single update. I calculate the credits each time, because a student only has a few courses and the total is always up to date this way.

## Business Assumptions and Design Decisions

The assignment left these points open, so these are the decisions I made.

| Question | Decision | Reason | Implementation | Limitation or consequence |
|---|---|---|---|---|
| What is a valid request? | It has a registration ID, a student ID, the active semester and 1 to 10 courses with sections | Incomplete requests cannot be evaluated | `ParseRequest` | The limit of 10 courses is fixed in the code |
| Who is eligible? | Students who exist and have status `ACTIVE` | Inactive, suspended and graduated students should not register | `CheckEligibility` | No special permissions or exceptions |
| Unpaid tuition? | The whole request is rejected | It is a rule about the student, not about one course | `CheckTuition` | No partial payments or payment plans |
| All or nothing, or course by course? | Each course is approved or rejected separately | One full section should not cost the student the other courses | `RegistrationItems`, status `PARTIALLY_APPROVED` | The student may need to send a second request |
| When is a prerequisite completed? | Only with status `PASSED` | A failed or withdrawn course was not completed | `EvaluateCourse` | No minimum grade |
| Can a passed course be taken again? | No, `ALREADY_COMPLETED` | Keeps seats for students who still need the course | `EvaluateCourse` | Retaking a course to improve a grade is not supported |
| Several sections of one course? | No, only the first one listed is accepted | A student needs only one section | `ResolveConflicts`, unique constraint | Changing section is not supported |
| Timetable conflict inside a request? | The course listed first wins | The list order is treated as the student's priority | `ResolveConflicts` | Students must list important courses first |
| Credit limit exceeded? | Courses are accepted in list order. One that does not fit is skipped and later ones are still checked | Uses the allowed credits as well as possible | `ResolveConflicts`, checked again in `CommitRegistration` | A smaller, later course can be accepted instead of a larger one |
| When is capacity updated? | Only when the registration is saved | Rejected courses must not use seats | `CommitRegistration` | A seat seen as free earlier can be gone at this point |
| How are duplicates found? | By registration ID. The same course can also not be taken again under a new ID | Uploads and events can arrive twice | Primary key, unique constraint | A corrected request needs a new ID, unless the first one failed |
| Notification fails? | The registration is kept and only the notification is marked as failed | The student has the seat, with or without a message | `Catch_notification_failure` | Failed notifications are not sent again automatically |
| Two students want the last seat? | The first one to be saved gets it | One seat can only be given once | Atomic update in `CommitRegistration` | The order depends on processing, not on upload time |
| What period does the report cover? | The active semester, from the beginning until now | Shows the current state in every report | `BuildReport` | No comparison between two reports |
| No requests in the period? | A report with zeros and a note is created | Shows that the system works and nothing happened | `BuildReport` | None |
| Dropping a course? | Not supported | I focused on registration | – | Students cannot give a seat back |

All times are stored in UTC.

## Deployment and Configuration

**Needed:** Azure subscription, Azure CLI, .NET 10 SDK, Azure Functions Core Tools v4.

1. **Create the resources** in one resource group and region:
   - Storage account with the containers `incoming`, `notifications` and `reports`
   - Azure SQL Database. Allow Azure services to access the server.
   - Function App: Flex Consumption, .NET 10 isolated, 512 MB, Application Insights on
   - Two Logic Apps on the Consumption plan
2. **Create the database:** run `database/schema.sql`, then `database/seed.sql`.
3. **Add two settings** to the Function App: `SqlConnectionString` and `StorageConnectionString`.
4. **Deploy the functions:**
   ```bash
   cd functions/CourseRegistration.Functions
   func azure functionapp publish <function-app-name>
   ```
5. **Load the workflows:** paste `workflow/registration.json` and `workflow/reporting.json` into the code view of the two Logic Apps. Set `functionBaseUrl` and `functionKey`, and replace the subscription and resource names with your own.
6. **Connect Event Grid:** run `az provider register --namespace Microsoft.EventGrid`, then authorise the Event Grid connection in the Logic App designer. Saving the workflow creates the event subscription.

To run the functions locally, put the same two settings into `local.settings.json`. This file is ignored by git. No keys or passwords are stored in this repository.

## Tests

I ran all the scenarios from T1 to T13 on the deployed system and they passed. I also added two more: a notification that fails, and two students who want the same last seat. The inputs, results and screenshots are in **[docs/test-results.md](docs/test-results.md)**.

## Monitoring

- **Logic Apps run history** shows every run with its status, duration, inputs and outputs. A failed step is marked in red, and the retry history shows every attempt.
- **Application Insights** collects the logs of the functions. Every error is logged with the operation name and whether it was temporary or permanent.
- **The database** keeps the final status and reason of every request.

For example, in T10 I can see in the run history that `CommitRegistration` failed with HTTP 422. The request was then marked as `FAILED` and no seat was taken.

T10 in the run history, with the failed step and the catch branch:

![Permanent failure in T10](docs/screenshots/t10-permanent-failure.png)

T9, where `CheckTuition` failed twice before it worked:

![Retry history in T9](docs/screenshots/t9-retry-history.png)

Application Insights shows the same failures from the function side. I ran the test set twice with the simulated failures, so it lists 8 failed calls: 4 temporary (503) and 4 permanent (422).

![Failed calls in Application Insights](docs/screenshots/application-insights-failures.png)

## Architecture and Scalability Questions

### 1. Workflow selection

I used Logic Apps on the Consumption plan. It saves the state of every run, so it is closest to **Standard** Step Functions.

- **Reliability:** I can open any run and see what happened in each step. This is important here, because a student may ask why a course was rejected.
- **Duration:** in my tests most runs took 1 to 5 seconds. A run with retries took 17 seconds.
- **Volume and cost:** a request with three courses uses about 20 actions. Express would be cheaper for very high volumes, but it keeps less history and can run the same workflow more than once.

My duplicate checks would also work if a workflow ran twice, so for a much bigger university I would consider Express, or Logic Apps Standard on Azure.

### 2. Database selection

I chose **Azure SQL**, which is similar to Amazon RDS. Students, courses, sections and enrolments are all connected, so a relational database fits well. I also needed transactions: when a registration is saved, the seats, enrolments, course results and status must all change together, or not at all.

**With more functions running at the same time,** the database would be the first thing I worry about. Each function opens a connection only for a short time and reuses it when possible. With too many calls the database could still get slow or run out of connections. These errors count as temporary, so they are retried. After that I would use a bigger database, limit the number of function instances and add a queue (question 4).

DynamoDB or Cosmos DB would scale more easily, but the seat, credit and timetable rules would be harder to get right.

### 3. Parallel processing

| Operation | Parallel or sequential | Reason |
|---|---|---|
| `CheckEligibility` and `CheckTuition` | Parallel | They read different data and do not need each other's result |
| `EvaluateCourse` for each course | Parallel | Each course is checked on its own |
| Different students' registrations | Parallel | They only meet when they want the same section |
| `ParseRequest` | First | Everything else needs the parsed request |
| `ResolveConflicts` | After all courses | Timetable and credit rules depend on the other courses and on their order |
| `CommitRegistration` | After `ResolveConflicts` | Saves the final decision |
| `SendNotification` | Last | The student should only be told about a saved result |

### 4. Scalability: 50,000 requests in ten minutes

This is about 83 requests per second. Uploading the files would not be the problem, but the steps after it would:

1. **Logic Apps.** 50,000 registrations with about 20 actions each are 1,000,000 actions. By default, a Consumption workflow is limited to 100,000 actions per five minutes, so it would need about 50 minutes instead of ten.
2. **Database.** Up to nine function calls per registration open a connection each, about 750 calls per second. My small serverless database could not handle this.
3. **Popular sections.** Students who want the same section update the same row, so these updates wait for each other.
4. **Retries.** When many calls fail at once, their retries add even more load.

**How a queue would help.** I would put a queue between the upload and the workflow. On AWS this is SQS, on Azure it is Service Bus.

- The queue takes all 50,000 requests right away, and the workflow processes them at a speed the database can handle.
- Requests are not lost during a failure. After several failed attempts they move to a dead-letter queue and can be checked later.
- With a FIFO queue grouped by student (sessions in Service Bus), one student's requests are processed in order.

The queue would not make the processing faster. Students would wait longer, but their requests would be safe in the queue. I would show them a "received" status first. My duplicate checks would still be needed, because a queue can deliver the same message twice.

### 5. Data consistency and reliability

**Two students, one last seat.** Both students can see one free seat in `EvaluateCourse`. The real decision is made later in `CommitRegistration`:

```sql
UPDATE CourseSections
   SET EnrolledCount = EnrolledCount + 1
 WHERE CourseId = @courseId AND SectionId = @sectionId AND Semester = @semester
   AND EnrolledCount < MaxCapacity;
```

The database lets only one update change the row at a time. The second one waits, finds no free seat, and the course is rejected with `CAPACITY_FULL`. I tested this in E2 by uploading two files together, and only one student got the seat.

**One student, two requests above the credit limit.** `CommitRegistration` locks the student's row first, so two requests of the same student are saved one after the other. It then reads the credits, enrolments and timetable again. The second request therefore sees the courses of the first one, and anything above the limit is rejected with `CREDIT_LIMIT_EXCEEDED`. I implemented this but did not write a separate test for it.

**The same step runs twice.** If a reply is lost, the workflow retries the call. `ParseRequest` recognises a retry from the same run, and `CommitRegistration` returns the saved result instead of saving again.

## Cost Analysis

**What I paid:** less than **$0.01** in December 2026, taken from my student credit. I checked this on 27 December in Azure Cost analysis for my resource group. The newest usage can appear there a day late.

| Service | Price model | In this project |
|---|---|---|
| Logic Apps | First 4,000 built-in actions per month free, then $0.000025 per action. $0.000125 per standard connector call | Main part of the cost, still below one cent |
| Azure Functions (Flex Consumption) | 250,000 executions and 100,000 GB-s per month free | $0.00 |
| Azure SQL | Free offer: 100,000 vCore seconds and 32 GB per month | $0.00 |
| Blob Storage | Per GB and operation | Below one cent |

**Estimate per registration** (three courses): about 20 actions and one Event Grid trigger, so around **$0.0006**. 50,000 registrations would cost about **$31** in Logic Apps, plus a larger database. Prices are US list prices from December 2026.

**What I did to keep the cost low**

- **Scheduled report:** every five minutes means 288 runs per day. This also keeps the database awake and would use up the free limit in a few days, so I turn the schedule off when I am not testing. For real use, once an hour would be enough.
- **Database:** it pauses when it is not used, and it stops at the free limit instead of creating charges.
- **Functions:** the smallest size (512 MB) and no always-ready instances, because the functions mostly wait for the database.

## Known Limitations

- **No queue:** a very large number of simultaneous uploads would be slowed down by service limits (question 4).
- **Slow first request:** the database pauses when nobody uses it and needs up to a minute to wake up. I had this problem while testing. The retries usually cover it.
- **Secrets:** the function key and connection strings are stored as settings. In production, I would use managed identities and Azure Key Vault.
- **Lost events:** Event Grid tries to deliver an event for 24 hours. There is no dead-letter storage for events that still fail.
- **Failure details:** the database records the main workflow step that failed. The exact function is visible in the run history.
- **Notifications:** they are simulated as files, and failed ones are not sent again automatically.
- **Missing features:** dropping a course, changing section, waiting lists and retaking passed courses.
- **One active semester:** it is changed directly in the database.
- **Manual setup:** I created the Azure resources in the portal, not with a script.
- **Test table:** `FaultInjection` exists only for testing and would be removed in production.
