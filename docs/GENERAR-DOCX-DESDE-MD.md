# Cómo Generar DOCX desde Markdown

Los archivos `.md` en esta carpeta son la fuente versionada en Git.  
Los archivos `.docx` derivados NO están versionados (ver `.gitignore`).

## ¿Por qué?

- **Markdown**: fuente legible, versionable, merge-friendly
- **DOCX**: formato binario, derivado, regenerable

## Opciones para Generar DOCX

### Opción 1: Pandoc (Recomendado)

**Instalación:**
```bash
# En Windows con Chocolatey
choco install pandoc

# O desde https://pandoc.org/installing.html
```

**Uso:**
```bash
cd docs/
pandoc guia-transforms-reconciliacion.md -o guia-transforms-reconciliacion.docx
```

**Ventaja:** Conversión limpia, preserva formato, tablas y código.

---

### Opción 2: LibreOffice (Alternativa)

**Instalación:**
```bash
# En Windows con Chocolatey
choco install libreoffice
```

**Uso (PowerShell):**
```powershell
$soffice = "C:\Program Files\LibreOffice\program\soffice.com"
& $soffice --headless --convert-to docx guia-transforms-reconciliacion.md
```

---

### Opción 3: Microsoft Word

1. Abrir Word
2. File → Open → guia-transforms-reconciliacion.md
3. Word abrirá el MD como documento
4. File → Save As → guia-transforms-reconciliacion.docx (formato Word)

---

## Archivos Derivados

Estos archivos se generan a partir del MD y NO deben ser versionados:

| Archivo | Generador | Frecuencia |
|---------|-----------|-----------|
| `guia-transforms-reconciliacion.docx` | Pandoc / LibreOffice / Word | Según necesidad |
| `documentacion-funcional.docx` | Mismo | Según necesidad |
| `*.pdf` | Pandoc / Word / PDF reader | Según necesidad |

---

## Workflow Recomendado

1. **Editar el `.md`** con tu editor favorito (VS Code, etc.)
2. **Versionar solo el `.md`** en Git
3. **Generar `.docx` localmente** con Pandoc cuando necesites compartir
4. **Nunca versionar el `.docx`** en Git

---

## Script de Automatización (Opcional)

Crear `tools/regenerar-docx.ps1`:

```powershell
param(
    [string]$Pandoc = "pandoc",
    [string]$DocsDir = "docs"
)

# Generar todos los MD → DOCX
Get-ChildItem -Path $DocsDir -Filter "*.md" | ForEach-Object {
    $input = $_.FullName
    $output = $input -replace "\.md$", ".docx"
    
    Write-Host "Generando: $($_.Name) → DOCX"
    & $Pandoc $input -o $output
}

Write-Host "✓ Conversión completada"
```

**Uso:**
```powershell
.\tools\regenerar-docx.ps1 -Pandoc "C:\Program Files\Pandoc\pandoc.exe"
```

---

## Troubleshooting

| Problema | Solución |
|----------|----------|
| Pandoc no encontrado | Instalar desde https://pandoc.org |
| Formato DOCX inválido | Usar versión estable de Pandoc |
| Tablas se ven mal | Regenerar con Pandoc, no con Word |
| Imágenes se pierden | El MD debe tener rutas relativas `![](path/to/image)` |

---

## Notas

- El MD es la fuente de verdad
- El DOCX es un artefacto de distribución
- Cambios siempre en el MD, luego regenerar DOCX
- Para GitHub: solo el MD necesita estar versionado

