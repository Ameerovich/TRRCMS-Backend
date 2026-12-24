using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Audit.Queries.GetRecordHistory;
using TRRCMS.Application.Common.Models;
using TRRCMS.Application.Persons.Commands.CreatePerson;
using TRRCMS.Application.Persons.Commands.DeletePerson;
using TRRCMS.Application.Persons.Commands.UpdatePerson;
using TRRCMS.Application.Persons.Dtos;
using TRRCMS.Application.Persons.Queries.GetAllPersons;
using TRRCMS.Application.Persons.Queries.GetPerson;
using TRRCMS.Application.IdentificationDocuments.Dtos;
using TRRCMS.Application.IdentificationDocuments.Queries.GetIdentificationDocumentsByPerson;
using TRRCMS.Application.IdentificationDocuments.Queries.DownloadIdentificationDocument;

namespace TRRCMS.WebAPI.Controllers;

/// <summary>
/// Person management API for individual identity records
/// </summary>
/// <remarks>
/// Manages individual person records for tenure rights documentation.
/// إضافة شخص جديد - إدارة بيانات الأشخاص
/// 
/// **What is a Person?**
/// A Person represents an individual's identity and contact information.
/// Persons can be linked to:
/// - Households (as head or member)
/// - Property units (via PersonPropertyRelation)
/// - Evidence/Documents (for identity verification)
/// 
/// **Person vs Household:**
/// - **Person**: Individual identity (name, national ID, contact)
/// - **Household**: Group demographics (family composition counts)
/// - A Person can be head of a Household
/// - Multiple Persons can belong to one Household
/// 
/// **Syrian Name Structure:**
/// Names follow the Arabic naming convention:
/// - الاسم الأول (First name): Personal given name
/// - اسم الأب (Father's name): Father's first name
/// - الكنية (Family name): Family/tribal/surname
/// - الاسم الأم (Mother's name): Optional, for disambiguation
/// 
/// **Full Name Format:**
/// `{FirstNameArabic} {FatherNameArabic} {FamilyNameArabic}`
/// Example: محمد أحمد الخالد (Mohammed Ahmed Al-Khaled)
/// 
/// **Permissions:**
/// - This controller uses Survey permissions
/// - View: Surveys_ViewAll (7004)
/// - Edit: Surveys_EditAll (7006)
/// 
/// **Alternative Endpoints:**
/// For field collectors working within a survey context:
/// - `POST /api/v1/Surveys/{surveyId}/persons` - Create person in survey
/// - `GET /api/v1/Households/{id}/persons` - Get persons by household
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize]
[Produces("application/json")]
public class PersonsController : ControllerBase
{
    private readonly IMediator _mediator;

    public PersonsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    // ==================== CREATE ====================

    /// <summary>
    /// Create a new person
    /// </summary>
    /// <remarks>
    /// Creates a new person record with identity and contact information.
    /// إضافة شخص جديد
    /// 
    /// **Use Case**: Register individuals for tenure documentation
    ///
    /// **Required Permission**: Surveys_EditAll (7006) - CanEditAllSurveys policy
    /// 
    /// **Form Steps (matching mobile/desktop UI):**
    /// 
    /// **Step 1 - Personal Info (الخطوة الأولى - المعلومات الشخصية):**
    /// | Field | Arabic | Required | Type | Description |
    /// |-------|--------|----------|------|-------------|
    /// | familyNameArabic | الكنية | ❌ No | string | Family/surname |
    /// | firstNameArabic | الاسم الأول | ❌ No | string | Given name |
    /// | fatherNameArabic | اسم الأب | ❌ No | string | Father's name |
    /// | motherNameArabic | الاسم الأم | ❌ No | string | Mother's name |
    /// | nationalId | الرقم الوطني | ❌ No | string | 11-digit national ID |
    /// | gender | الجنس | ❌ No | enum | 1=Male (ذكر), 2=Female (أنثى) |
    /// | nationality | الجنسية | ❌ No | enum | 1=Syrian (سوري), 2=Palestinian (فلسطيني), 3=Iraqi (عراقي), etc. |
    /// | dateOfBirth | تاريخ الميلاد | ❌ No | DateTime | Full date or year-only (e.g., "1985-01-01T00:00:00Z") |
    ///
    /// **Step 2 - Contact Info (الخطوة الثانية - معلومات الاتصال):**
    /// | Field | Arabic | Required | Type | Description |
    /// |-------|--------|----------|------|-------------|
    /// | email | البريد الالكتروني | ❌ No | string | Email address |
    /// | mobileNumber | رقم الموبايل | ❌ No | string | Mobile phone |
    /// | phoneNumber | رقم الهاتف | ❌ No | string | Landline phone |
    ///
    /// **Example Request - Full data:**
    /// ```json
    /// {
    ///   "familyNameArabic": "الخالد",
    ///   "firstNameArabic": "محمد",
    ///   "fatherNameArabic": "أحمد",
    ///   "motherNameArabic": "فاطمة",
    ///   "nationalId": "01234567890",
    ///   "gender": 1,
    ///   "nationality": 1,
    ///   "dateOfBirth": "1985-06-15T00:00:00Z",
    ///   "email": "mohammed.khaled@gmail.com",
    ///   "mobileNumber": "+963 991 234 567",
    ///   "phoneNumber": "021 234 5678"
    /// }
    /// ```
    ///
    /// **Example Request - Minimal data (all fields optional):**
    /// ```json
    /// {
    ///   "firstNameArabic": "أحمد",
    ///   "gender": 1
    /// }
    /// ```
    ///
    /// **Example Response:**
    /// ```json
    /// {
    ///   "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "familyNameArabic": "الخالد",
    ///   "firstNameArabic": "محمد",
    ///   "fatherNameArabic": "أحمد",
    ///   "motherNameArabic": "فاطمة",
    ///   "nationalId": "01234567890",
    ///   "gender": 1,
    ///   "nationality": 1,
    ///   "dateOfBirth": "1985-06-15T00:00:00Z",
    ///   "email": "mohammed.khaled@gmail.com",
    ///   "mobileNumber": "+963 991 234 567",
    ///   "phoneNumber": "021 234 5678",
    ///   "householdId": null,
    ///   "relationshipToHead": null,
    ///   "fullNameArabic": "محمد أحمد الخالد",
    ///   "age": 40,
    ///   "createdAtUtc": "2026-01-31T10:00:00Z",
    ///   "createdBy": "fd9dc9d5-9757-44b9-b14a-0cbe4715ede5",
    ///   "lastModifiedAtUtc": null,
    ///   "lastModifiedBy": null,
    ///   "isDeleted": false
    /// }
    /// ```
    /// </remarks>
    /// <param name="command">Person creation data</param>
    /// <returns>Created person with generated ID and computed fields</returns>
    /// <response code="201">Person created successfully</response>
    /// <response code="400">Validation error - check field formats (e.g., nationalId must be 11 digits, dateOfBirth cannot be in future)</response>
    /// <response code="401">Not authenticated - valid JWT token required</response>
    /// <response code="403">Not authorized - requires Surveys_EditAll permission</response>
    [HttpPost]
    [Authorize(Policy = "CanEditAllSurveys")]
    [ProducesResponseType(typeof(PersonDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PersonDto>> CreatePerson([FromBody] CreatePersonCommand command)
    {
        var result = await _mediator.Send(command);
        return CreatedAtAction(nameof(GetPerson), new { id = result.Id }, result);
    }

    // ==================== UPDATE ====================

    /// <summary>
    /// Update an existing person
    /// </summary>
    /// <remarks>
    /// Updates person details. Only provided fields will be updated (partial update supported).
    /// تعديل بيانات شخص
    /// 
    /// **Use Case**: Correct personal data, update contact information
    /// 
    /// **Required Permission**: Surveys_EditAll (7006) - CanEditAllSurveys policy
    /// 
    /// **Updatable Fields (all optional):**
    /// - Personal: familyNameArabic, firstNameArabic, fatherNameArabic, motherNameArabic
    /// - Identity: nationalId, gender (enum: 1=Male, 2=Female), nationality (enum: 1=Syrian, etc.), dateOfBirth (DateTime)
    /// - Contact: email, mobileNumber, phoneNumber
    ///
    /// **Note:** `householdId` and `relationshipToHead` are managed through
    /// the Household endpoints, not directly on Person.
    ///
    /// **Example Request - Update contact info only:**
    /// ```json
    /// {
    ///   "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "email": "new.email@gmail.com",
    ///   "mobileNumber": "+963 992 345 678"
    /// }
    /// ```
    ///
    /// **Example Request - Correct name spelling:**
    /// ```json
    /// {
    ///   "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "firstNameArabic": "محمّد",
    ///   "fatherNameArabic": "أحمد"
    /// }
    /// ```
    ///
    /// **Example Request - Update identity information:**
    /// ```json
    /// {
    ///   "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "nationalId": "01234567890",
    ///   "gender": 1,
    ///   "nationality": 1,
    ///   "dateOfBirth": "1985-06-15T00:00:00Z"
    /// }
    /// ```
    ///
    /// **Example Response:**
    /// ```json
    /// {
    ///   "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "familyNameArabic": "الخالد",
    ///   "firstNameArabic": "محمّد",
    ///   "fatherNameArabic": "أحمد",
    ///   "motherNameArabic": "فاطمة",
    ///   "nationalId": "01234567890",
    ///   "gender": 1,
    ///   "nationality": 1,
    ///   "dateOfBirth": "1985-06-15T00:00:00Z",
    ///   "email": "new.email@gmail.com",
    ///   "mobileNumber": "+963 992 345 678",
    ///   "phoneNumber": "021 234 5678",
    ///   "householdId": null,
    ///   "relationshipToHead": null,
    ///   "fullNameArabic": "محمّد أحمد الخالد",
    ///   "age": 40,
    ///   "createdAtUtc": "2026-01-31T10:00:00Z",
    ///   "createdBy": "fd9dc9d5-9757-44b9-b14a-0cbe4715ede5",
    ///   "lastModifiedAtUtc": "2026-01-31T14:30:00Z",
    ///   "lastModifiedBy": "fd9dc9d5-9757-44b9-b14a-0cbe4715ede5",
    ///   "isDeleted": false
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Person ID to update (must match ID in body)</param>
    /// <param name="command">Person update data (only include fields to change)</param>
    /// <returns>Updated person details with computed fields</returns>
    /// <response code="200">Person updated successfully</response>
    /// <response code="400">Validation error or ID mismatch between URL and body</response>
    /// <response code="401">Not authenticated - valid JWT token required</response>
    /// <response code="403">Not authorized - requires Surveys_EditAll permission</response>
    /// <response code="404">Person not found</response>
    [HttpPut("{id}")]
    [Authorize(Policy = "CanEditAllSurveys")]
    [ProducesResponseType(typeof(PersonDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PersonDto>> UpdatePerson(Guid id, [FromBody] UpdatePersonCommand command)
    {
        if (id != command.Id)
        {
            return BadRequest(new { message = "ID in URL does not match ID in request body" });
        }

        var result = await _mediator.Send(command);
        return Ok(result);
    }

    // ==================== GET BY ID ====================

    /// <summary>
    /// Get person by ID
    /// </summary>
    /// <remarks>
    /// Retrieves detailed information about a specific person.
    /// عرض المعلومات الشخصية
    /// 
    /// **Use Case**: View person details, verify identity information
    /// 
    /// **Required Permission**: Surveys_ViewAll (7004) - CanViewAllSurveys policy
    /// 
    /// **Response includes:**
    /// - Personal identification (names in Arabic, national ID, gender, nationality)
    /// - Contact information (email, phone numbers)
    /// - Date of birth (full date, not just year)
    /// - Household context (if assigned to a household, includes relationshipToHead enum)
    /// - Computed properties:
    ///   - `fullNameArabic`: Concatenated full name
    ///   - `age`: Calculated from dateOfBirth
    /// - Complete audit trail
    ///
    /// **Example Response:**
    /// ```json
    /// {
    ///   "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "familyNameArabic": "الخالد",
    ///   "firstNameArabic": "محمد",
    ///   "fatherNameArabic": "أحمد",
    ///   "motherNameArabic": "فاطمة",
    ///   "nationalId": "01234567890",
    ///   "gender": 1,
    ///   "nationality": 1,
    ///   "dateOfBirth": "1985-06-15T00:00:00Z",
    ///   "email": "mohammed.khaled@gmail.com",
    ///   "mobileNumber": "+963 991 234 567",
    ///   "phoneNumber": "021 234 5678",
    ///   "householdId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///   "relationshipToHead": 1,
    ///   "fullNameArabic": "محمد أحمد الخالد",
    ///   "age": 40,
    ///   "createdAtUtc": "2026-01-31T10:00:00Z",
    ///   "createdBy": "fd9dc9d5-9757-44b9-b14a-0cbe4715ede5",
    ///   "lastModifiedAtUtc": "2026-01-31T14:30:00Z",
    ///   "lastModifiedBy": "fd9dc9d5-9757-44b9-b14a-0cbe4715ede5",
    ///   "isDeleted": false,
    ///   "deletedAtUtc": null,
    ///   "deletedBy": null
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Person ID (GUID)</param>
    /// <returns>Person details with computed properties</returns>
    /// <response code="200">Person found and returned</response>
    /// <response code="401">Not authenticated - valid JWT token required</response>
    /// <response code="403">Not authorized - requires Surveys_ViewAll permission</response>
    /// <response code="404">Person not found</response>
    [HttpGet("{id}")]
    [Authorize(Policy = "CanViewAllSurveys")]
    [ProducesResponseType(typeof(PersonDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PersonDto>> GetPerson(Guid id)
    {
        var query = new GetPersonQuery(id);
        var result = await _mediator.Send(query);

        if (result == null)
        {
            return NotFound(new { message = $"Person with ID {id} not found" });
        }

        return Ok(result);
    }

    // ==================== IDENTIFICATION DOCUMENTS ====================

    /// <summary>
    /// Get all identification documents for a person
    /// الحصول على جميع وثائق التعريف لشخص معين
    /// </summary>
    /// <remarks>
    /// **Purpose**: Retrieves all identification documents (personal ID photos, family records, photos)
    /// linked to a specific person. Returns newest first.
    ///
    /// **Required permissions**: Surveys_ViewOwn (CanViewOwnSurveys) — granted to OfficeClerk,
    /// FieldCollector, FieldSupervisor, DataManager, Analyst, and Administrator.
    /// </remarks>
    /// <param name="personId">Person ID</param>
    /// <returns>List of identification documents (may be empty)</returns>
    /// <response code="200">Success. Returns list of identification documents.</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Not authorized — requires Surveys_ViewOwn permission</response>
    [HttpGet("{personId}/identification-documents")]
    [Authorize(Policy = "CanViewOwnSurveys")]
    [ProducesResponseType(typeof(List<IdentificationDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<List<IdentificationDocumentDto>>> GetIdentificationDocuments(Guid personId)
    {
        var query = new GetIdentificationDocumentsByPersonQuery(personId);
        var result = await _mediator.Send(query);
        return Ok(result);
    }

    /// <summary>
    /// Download an identification document
    /// تحميل وثيقة التعريف
    /// </summary>
    /// <remarks>
    /// **Purpose**: Downloads a specific identification document (PDF, JPG, PNG) for a person.
    /// Returns the file as binary stream with appropriate Content-Type header.
    ///
    /// **Required permissions**: Surveys_ViewOwn (CanViewOwnSurveys) — granted to OfficeClerk,
    /// FieldCollector, FieldSupervisor, DataManager, Analyst, and Administrator.
    ///
    /// **Example Usage:**
    /// ```
    /// GET /api/v1/persons/7bc92e51-8234-4123-a1bc-9d852f33bcd7/identification-documents/a1b2c3d4-e5f6-4a8b-9c0d-1e2f3a4b5c6d/download
    /// ```
    /// </remarks>
    /// <param name="personId">Person ID</param>
    /// <param name="documentId">Identification document ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>File stream of the document</returns>
    /// <response code="200">File downloaded successfully</response>
    /// <response code="401">Not authenticated</response>
    /// <response code="403">Not authorized — requires Surveys_ViewOwn permission</response>
    /// <response code="404">Document or person not found</response>
    [HttpGet("{personId}/identification-documents/{documentId}/download")]
    [Authorize(Policy = "CanViewOwnSurveys")]
    [Produces("application/pdf", "image/jpeg", "image/png")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DownloadIdentificationDocument(Guid personId, Guid documentId, CancellationToken cancellationToken)
    {
        var query = new DownloadIdentificationDocumentQuery(personId, documentId);
        var result = await _mediator.Send(query, cancellationToken);

        return File(result.FileStream, result.MimeType, result.FileName, enableRangeProcessing: true);
    }

    // ==================== GET ALL ====================

    /// <summary>
    /// Get all persons
    /// </summary>
    /// <remarks>
    /// Retrieves all persons in the system.
    /// 
    /// **Use Case**: Reporting, data export, administrative review
    /// 
    /// **Required Permission**: Surveys_ViewAll (7004) - CanViewAllSurveys policy
    /// 
    /// **Note**: For large datasets, consider using:
    /// - `GET /api/v1/Households/{id}/persons` - Persons by household
    /// - `GET /api/v1/Surveys/{surveyId}/persons` - Persons in a survey
    /// - Search/filter endpoints (when available)
    /// 
    /// **Example Response:**
    /// ```json
    /// [
    ///   {
    ///     "id": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///     "familyNameArabic": "الخالد",
    ///     "firstNameArabic": "محمد",
    ///     "fatherNameArabic": "أحمد",
    ///     "nationalId": "01234567890",
    ///     "gender": 1,
    ///     "nationality": 1,
    ///     "dateOfBirth": "1985-06-15T00:00:00Z",
    ///     "fullNameArabic": "محمد أحمد الخالد",
    ///     "age": 40,
    ///     "householdId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///     "relationshipToHead": 1,
    ///     "createdAtUtc": "2026-01-31T10:00:00Z"
    ///   },
    ///   {
    ///     "id": "8cd03f62-9345-5234-b2cd-0e963g44bgc8",
    ///     "familyNameArabic": "العلي",
    ///     "firstNameArabic": "فاطمة",
    ///     "fatherNameArabic": "خالد",
    ///     "nationalId": null,
    ///     "gender": 2,
    ///     "nationality": 1,
    ///     "dateOfBirth": "1990-03-22T00:00:00Z",
    ///     "fullNameArabic": "فاطمة خالد العلي",
    ///     "age": 35,
    ///     "householdId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    ///     "relationshipToHead": 2,
    ///     "createdAtUtc": "2026-01-31T10:30:00Z"
    ///   }
    /// ]
    /// ```
    /// </remarks>
    /// <returns>List of all persons</returns>
    /// <response code="200">Success - returns array of persons (may be empty)</response>
    /// <response code="401">Not authenticated - valid JWT token required</response>
    /// <response code="403">Not authorized - requires Surveys_ViewAll permission</response>
    [HttpGet]
    [Authorize(Policy = "CanViewAllSurveys")]
    [ProducesResponseType(typeof(PagedResult<PersonDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<PersonDto>>> GetAllPersons([FromQuery] GetAllPersonsQuery query)
    {
        var result = await _mediator.Send(query);
        return Ok(result);
    }

    // ==================== DELETE ====================

    /// <summary>
    /// Soft delete a person and all related data
    /// حذف الشخص مع جميع البيانات المرتبطة
    /// </summary>
    /// <remarks>
    /// **Use Case**: Remove a person that was added by mistake or is no longer relevant
    ///
    /// **Required Permission**: Surveys_EditAll (7006) - CanEditAllSurveys policy
    ///
    /// **Cascade Delete Behavior**:
    /// This operation will soft delete:
    /// - The Person itself
    /// - All PersonPropertyRelations linked to this person
    /// - All Evidences linked to those relations
    /// - All Evidences directly linked to this person (e.g., ID documents)
    ///
    /// **Important**: Only works when the related survey is in **Draft** status.
    /// If the survey is Finalized or Completed, the delete will be rejected.
    ///
    /// **Example Request**:
    /// ```
    /// DELETE /api/v1/Persons/7bc92e51-8234-4123-a1bc-9d852f33bcd7
    /// ```
    ///
    /// **Example Response**:
    /// ```json
    /// {
    ///   "primaryEntityId": "7bc92e51-8234-4123-a1bc-9d852f33bcd7",
    ///   "primaryEntityType": "Person",
    ///   "affectedEntities": [
    ///     { "entityId": "7bc92e51-...", "entityType": "Person", "entityIdentifier": "محمد أحمد الخالد" },
    ///     { "entityId": "d6ad6c6f-...", "entityType": "PersonPropertyRelation", "entityIdentifier": "Relation Owner" },
    ///     { "entityId": "e7be7d7g-...", "entityType": "Evidence", "entityIdentifier": "tabu_green.pdf" },
    ///     { "entityId": "f8cf8e8h-...", "entityType": "Evidence", "entityIdentifier": "national_id.pdf" }
    ///   ],
    ///   "totalAffected": 4,
    ///   "deletedAtUtc": "2026-02-14T10:00:00Z",
    ///   "message": "Person deleted successfully along with 1 relation(s) and their evidence(s)"
    /// }
    /// ```
    /// </remarks>
    /// <param name="id">Person ID (GUID) to delete</param>
    /// <returns>Delete result with all affected entity IDs</returns>
    /// <response code="200">Person and related data deleted successfully</response>
    /// <response code="400">Survey is not in Draft status or person is already deleted</response>
    /// <response code="401">Not authenticated - valid JWT token required</response>
    /// <response code="403">Not authorized - requires Surveys_EditAll permission</response>
    /// <response code="404">Person not found</response>
    [HttpDelete("{id}")]
    [Authorize(Policy = "CanEditAllSurveys")]
    [ProducesResponseType(typeof(DeleteResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeleteResultDto>> DeletePerson(Guid id)
    {
        var command = new DeletePersonCommand { PersonId = id };
        var result = await _mediator.Send(command);
        return Ok(result);
    }

    // ==================== HISTORY ====================

    /// <summary>
    /// Change history of a person: what changed, old and new values, when, and who did it
    /// </summary>
    /// <remarks>
    /// Newest first. Users limited to their own surveys get 403 for a person outside them.
    /// A deleted person keeps its history.
    /// </remarks>
    /// <param name="id">Person GUID</param>
    /// <param name="includeRelated">Also return changes of the documents and relations that belong to the person (default true)</param>
    /// <param name="fromDate">Earliest change (UTC). Optional.</param>
    /// <param name="toDate">Latest change (UTC). Optional.</param>
    /// <param name="pageNumber">Page number, starting at 1</param>
    /// <param name="pageSize">Entries per page (1–100, default 50)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    [HttpGet("{id:guid}/history")]
    [Authorize(Policy = "CanViewOwnSurveys")]
    [ProducesResponseType(typeof(PagedResult<RecordHistoryEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<RecordHistoryEntryDto>>> GetHistory(
        Guid id,
        [FromQuery] bool includeRelated = true,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _mediator.Send(new GetRecordHistoryQuery
        {
            RecordType = AuditedRecordType.Person,
            RecordId = id,
            IncludeRelated = includeRelated,
            FromDate = fromDate,
            ToDate = toDate,
            PageNumber = pageNumber,
            PageSize = pageSize
        }, cancellationToken));
    }
}