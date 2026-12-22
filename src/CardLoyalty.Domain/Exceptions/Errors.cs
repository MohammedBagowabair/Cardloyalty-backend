namespace CardLoyalty.Domain.Exceptions;

/// <summary>
/// Catalog of every error code the API can return. Codes are stable — the mobile app can
/// switch on them. Never renumber an existing code.
/// </summary>
public static class Errors
{
    // ── General 1xxx ────────────────────────────────────────────────────
    public static readonly AppError Validation = new(1000, 400, "One or more validation errors occurred.", "البيانات المدخلة غير صحيحة.");
    public static readonly AppError NotFound = new(1001, 404, "The requested record was not found.", "السجل المطلوب غير موجود.");
    public static readonly AppError Forbidden = new(1002, 403, "You do not have permission to perform this action.", "ليس لديك صلاحية لتنفيذ هذا الإجراء.");
    public static readonly AppError Unauthorized = new(1003, 401, "Authentication is required.", "يجب تسجيل الدخول أولاً.");
    public static readonly AppError ConcurrencyConflict = new(1004, 409, "The record was changed by another operation. Please retry.", "تم تعديل السجل من عملية أخرى، يرجى إعادة المحاولة.");
    public static readonly AppError DuplicateRecord = new(1005, 409, "This record already exists.", "هذا السجل موجود مسبقاً.");
    public static readonly AppError Internal = new(1999, 500, "An unexpected error occurred.", "حدث خطأ غير متوقع.");

    // ── Auth 2xxx ───────────────────────────────────────────────────────
    public static readonly AppError InvalidPhone = new(2001, 400, "The phone number is not valid.", "رقم الجوال غير صحيح.");
    public static readonly AppError OtpCooldown = new(2002, 429, "Please wait before requesting a new code.", "يرجى الانتظار قبل طلب رمز جديد.");
    public static readonly AppError OtpTooManyRequests = new(2003, 429, "Too many code requests. Try again later.", "طلبات كثيرة للرمز، حاول لاحقاً.");
    public static readonly AppError OtpInvalid = new(2004, 400, "The verification code is incorrect.", "رمز التحقق غير صحيح.");
    public static readonly AppError OtpExpired = new(2005, 400, "The verification code has expired. Request a new one.", "انتهت صلاحية رمز التحقق، اطلب رمزاً جديداً.");
    public static readonly AppError OtpTooManyAttempts = new(2006, 429, "Too many wrong attempts. Request a new code.", "محاولات خاطئة كثيرة، اطلب رمزاً جديداً.");
    public static readonly AppError InvalidCredentials = new(2007, 401, "Invalid email or password.", "البريد الإلكتروني أو كلمة المرور غير صحيحة.");
    public static readonly AppError UserInactive = new(2008, 403, "This account is disabled.", "هذا الحساب موقوف.");
    public static readonly AppError InvalidRefreshToken = new(2009, 401, "Session expired. Please sign in again.", "انتهت الجلسة، يرجى تسجيل الدخول مجدداً.");
    public static readonly AppError OtpSendFailed = new(2010, 503, "Could not send the verification code. Try again.", "تعذر إرسال رمز التحقق، حاول مرة أخرى.");

    // ── Business 3xxx ───────────────────────────────────────────────────
    public static readonly AppError BusinessNotFound = new(3001, 404, "Business not found.", "النشاط التجاري غير موجود.");
    public static readonly AppError BusinessNotOperational = new(3002, 403, "This business is not active.", "هذا النشاط التجاري غير مفعّل.");
    public static readonly AppError BusinessInvalidStatusChange = new(3003, 400, "This status change is not allowed.", "لا يمكن تغيير الحالة بهذا الشكل.");
    public static readonly AppError NotBusinessMember = new(3004, 403, "You are not a member of this business.", "لست عضواً في هذا النشاط التجاري.");
    public static readonly AppError StaffAlreadyMember = new(3005, 409, "This user is already a member of the business.", "هذا المستخدم عضو بالفعل في النشاط.");
    public static readonly AppError CannotModifyOwner = new(3006, 400, "The owner cannot be removed or changed.", "لا يمكن حذف أو تعديل المالك.");
    public static readonly AppError PlanLimitReached = new(3007, 403, "Your subscription plan limit has been reached.", "تم الوصول لحد باقة الاشتراك.");
    public static readonly AppError SubscriptionExpired = new(3008, 402, "The business subscription has expired.", "انتهى اشتراك النشاط التجاري.");
    public static readonly AppError CategoryNotFound = new(3009, 400, "Category not found or inactive.", "التصنيف غير موجود أو غير مفعّل.");
    public static readonly AppError CityNotFound = new(3010, 400, "City not found or inactive.", "المدينة غير موجودة أو غير مفعّلة.");
    public static readonly AppError MemberNotFound = new(3011, 404, "Staff member not found.", "الموظف غير موجود.");
    public static readonly AppError BranchNotFound = new(3012, 404, "Branch not found.", "الفرع غير موجود.");

    // ── Programs 4xxx ───────────────────────────────────────────────────
    public static readonly AppError ProgramNotFound = new(4001, 404, "Loyalty program not found.", "برنامج الولاء غير موجود.");
    public static readonly AppError ProgramInactive = new(4002, 400, "This loyalty program is not active.", "برنامج الولاء غير مفعّل.");
    public static readonly AppError ProgramInvalidStructure = new(4003, 400, "The program rewards are not valid.", "مكافآت البرنامج غير صحيحة.");
    public static readonly AppError ProgramStructureLocked = new(4004, 409, "Customers already hold cards for this program. Stamp count and reward stages can no longer change — create a new program instead.", "يوجد عملاء لديهم بطاقات في هذا البرنامج، لا يمكن تغيير عدد الأختام أو مراحل المكافآت. أنشئ برنامجاً جديداً.");

    // ── Stamps 5xxx ─────────────────────────────────────────────────────
    public static readonly AppError QrInvalid = new(5001, 400, "Invalid customer code.", "رمز العميل غير صالح.");
    public static readonly AppError QrExpired = new(5002, 400, "The customer code has expired. Ask the customer to refresh it.", "انتهت صلاحية رمز العميل، اطلب من العميل تحديثه.");
    public static readonly AppError QrAlreadyUsed = new(5003, 409, "This customer code was already used for stamping.", "تم استخدام رمز العميل مسبقاً للختم.");
    public static readonly AppError SelfStampNotAllowed = new(5004, 403, "You cannot stamp your own card.", "لا يمكنك ختم بطاقتك الشخصية.");
    public static readonly AppError StampCooldown = new(5005, 429, "This card was stamped recently. Try again later.", "تم ختم البطاقة مؤخراً، حاول لاحقاً.");
    public static readonly AppError DailyStampLimit = new(5006, 429, "Daily stamp limit reached for this customer.", "وصل العميل للحد اليومي من الأختام.");
    public static readonly AppError InvalidStampQuantity = new(5007, 400, "Invalid number of stamps.", "عدد الأختام غير صحيح.");
    public static readonly AppError CustomerInactive = new(5008, 403, "This customer account is disabled.", "حساب العميل موقوف.");
    public static readonly AppError RevokeNotAllowed = new(5009, 400, "This transaction can no longer be revoked.", "لا يمكن إلغاء هذه العملية.");
    public static readonly AppError TransactionNotFound = new(5010, 404, "Transaction not found.", "العملية غير موجودة.");
    public static readonly AppError CardFull = new(5011, 409, "The card is full. Redeem the final reward first.", "البطاقة مكتملة، يجب استلام المكافأة النهائية أولاً.");
    public static readonly AppError UndoWindowExpired = new(5012, 400, "This action can no longer be undone.", "انتهت مهلة التراجع عن هذه العملية.");
    public static readonly AppError NoActiveVisit = new(5013, 403, "Scan the customer's code first.", "امسح رمز العميل أولاً.");

    // ── Rewards 6xxx ────────────────────────────────────────────────────
    public static readonly AppError RewardNotFound = new(6001, 404, "Reward not found.", "المكافأة غير موجودة.");
    public static readonly AppError RewardNotAvailable = new(6002, 409, "This reward is no longer available.", "المكافأة غير متاحة.");
    public static readonly AppError RewardExpired = new(6003, 400, "This reward has expired.", "انتهت صلاحية المكافأة.");
    public static readonly AppError RewardWrongCustomer = new(6004, 403, "This reward belongs to another customer.", "هذه المكافأة تخص عميلاً آخر.");

    // ── Files 7xxx ──────────────────────────────────────────────────────
    public static readonly AppError FileEmpty = new(7001, 400, "The file is empty.", "الملف فارغ.");
    public static readonly AppError FileTooLarge = new(7002, 400, "The file is too large.", "حجم الملف كبير جداً.");
    public static readonly AppError FileTypeNotAllowed = new(7003, 400, "This file type is not allowed.", "نوع الملف غير مسموح.");
}
