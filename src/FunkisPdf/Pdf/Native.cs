using System.Runtime.InteropServices;

namespace FunkisPdf.Pdf;

// Thin interop layer over PDFium (bblanchon/pdfium-binaries). Only the functions we use.
// "unsigned long" in C is 32 bits on Windows but 64 bits on macOS/Linux, hence CULong.
internal static unsafe partial class Native
{
    const string Lib = "pdfium";

    public const int FPDF_ANNOT = 0x01;
    public const int FPDFBitmap_BGRA = 4;
    public const uint FPDF_NO_INCREMENTAL = 1 << 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_MATRIX { public float a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_RECTF { public float left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_SIZEF { public float width, height; }

    // FPDF_FILEWRITE plus a field of our own (State) after it that identifies our MemoryStream.
    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged<FileWrite*, void*, CULong, int> WriteBlock;
        public IntPtr State;
    }

    [LibraryImport(Lib)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Lib)] public static partial IntPtr FPDF_LoadMemDocument64(void* data, nuint size, IntPtr password);
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(IntPtr doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(IntPtr doc);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetLastError();
    [LibraryImport(Lib)] public static partial int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, FS_SIZEF* size);
    [LibraryImport(Lib)] public static partial IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(IntPtr page);

    [LibraryImport(Lib)] public static partial IntPtr FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, CULong color);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(IntPtr bitmap);
    [LibraryImport(Lib)] public static partial void FPDF_RenderPageBitmapWithMatrix(IntPtr bitmap, IntPtr page, FS_MATRIX* matrix, FS_RECTF* clipping, int flags);

    [LibraryImport(Lib)] public static partial int FPDF_SaveAsCopy(IntPtr doc, FileWrite* fileWrite, CULong flags);

    [LibraryImport(Lib)] public static partial IntPtr FPDFText_LoadPage(IntPtr page);
    [LibraryImport(Lib)] public static partial void FPDFText_ClosePage(IntPtr textPage);
    [LibraryImport(Lib)] public static partial int FPDFText_CountChars(IntPtr textPage);
    [LibraryImport(Lib)] public static partial int FPDFText_GetText(IntPtr textPage, int start, int count, ushort* result);
    [LibraryImport(Lib)] public static partial int FPDFText_GetCharBox(IntPtr textPage, int index, double* left, double* right, double* bottom, double* top);
    public const int FPDF_PAGEOBJ_PATH = 2;
    public const int FPDF_PAGEOBJ_FORM = 5;
    public const int FPDF_SEGMENT_LINETO = 0;
    public const int FPDF_SEGMENT_BEZIERTO = 1;
    public const int FPDF_SEGMENT_MOVETO = 2;

    [LibraryImport(Lib)] public static partial int FPDFPage_GetRotation(IntPtr page);
    [LibraryImport(Lib)] public static partial void FPDFPage_SetRotation(IntPtr page, int rotate);
    [LibraryImport(Lib)] public static partial int FPDFPage_CountObjects(IntPtr page);
    [LibraryImport(Lib)] public static partial IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_GetType(IntPtr obj);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_GetMatrix(IntPtr obj, FS_MATRIX* matrix);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_GetBounds(IntPtr obj, float* left, float* bottom, float* right, float* top);
    [LibraryImport(Lib)] public static partial int FPDFPath_CountSegments(IntPtr path);
    [LibraryImport(Lib)] public static partial IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
    [LibraryImport(Lib)] public static partial int FPDFPathSegment_GetPoint(IntPtr segment, float* x, float* y);
    [LibraryImport(Lib)] public static partial int FPDFPathSegment_GetType(IntPtr segment);
    [LibraryImport(Lib)] public static partial int FPDFPathSegment_GetClose(IntPtr segment);
    [LibraryImport(Lib)] public static partial int FPDFFormObj_CountObjects(IntPtr form);
    [LibraryImport(Lib)] public static partial IntPtr FPDFFormObj_GetObject(IntPtr form, CULong index);

    [LibraryImport(Lib)] public static partial void FPDFPage_Delete(IntPtr doc, int index);
    [LibraryImport(Lib)] public static partial int FPDF_MovePages(IntPtr doc, int* pageIndices, CULong length, int destIndex);

    [LibraryImport(Lib)] public static partial int FPDF_PageToDevice(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, double pageX, double pageY, int* deviceX, int* deviceY);
}
