// Interop JS propio de IntegraRH.
// Descarga en el navegador un archivo generado en C#, recibido como base64,
// para preservar el BOM UTF-8 y los acentos (no se usa data: URL).
window.integrarhDownloadFile = function (fileName, base64Content, contentType) {
    const binary = atob(base64Content);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) {
        bytes[i] = binary.charCodeAt(i);
    }

    const blob = new Blob([bytes], { type: contentType || "application/octet-stream" });
    const url = URL.createObjectURL(blob);

    const a = document.createElement("a");
    a.href = url;
    a.download = fileName || "download";
    document.body.appendChild(a);
    a.click();

    document.body.removeChild(a);
    URL.revokeObjectURL(url);
};
