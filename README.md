# CentauriLens

Recorta cualquier zona de la pantalla de Windows con una tecla para **buscarla en Google Lens** o **traducirla al momento**, encima del texto original.

![Traducción sobre la propia pantalla](docs/captura.png)

## Descargar

Baja `CentauriLens-1.1.zip` de [Releases](../../releases/latest), descomprímelo y abre `CentauriLens.exe`. No hay que instalar nada (Windows 10/11 de 64 bits). El programa no está firmado, así que Windows puede avisar la primera vez: "Más información" → "Ejecutar de todas formas".

## Uso

| Tecla | Acción |
|---|---|
| `F7` | Congela la pantalla; arrastra para elegir una zona |
| `Enter` o `B` | Buscar en Google Lens, en tu navegador |
| `T` | Traducir encima; otra vez, ver el original |
| `C` | Copiar el texto o la traducción |
| `Ctrl+C` | Copiar la imagen |
| `Esc` | Salir |

Si `F7` está ocupada usa la primera tecla F libre. Con clic derecho en el icono junto al reloj se cambian la tecla y el idioma, y se activa el inicio con Windows.

## Idiomas

Traduce a los 249 idiomas de Google Traductor y reconoce sus 31 alfabetos sin tener que indicar cuál es: latino, cirílico, griego, árabe, hebreo, chino y japonés, coreano, devanagari, bengalí, tamil, telugu, tailandés, jemer, birmano, tibetano, etíope, silabario inuktitut, tifinagh, n'ko, ol chiki, meitei y otros.

La precisión varía con el alfabeto, el tamaño de la letra y el tipo de letra. El texto manuscrito y el escrito en vertical pueden fallar.

## Privacidad

- El texto se lee en tu equipo.
- Al traducir se envía a Google Translate solo el texto.
- Al buscar se envía el recorte a Google Lens desde tu navegador.
- No se guarda ninguna imagen en disco.

La búsqueda y la traducción usan accesos web de Google que no son una API oficial: podrían cambiar o limitar el número de peticiones. Este proyecto no tiene relación con Google.

## Compilar

Con el SDK de .NET 10:

```
dotnet publish App -c Release -o CentauriLens
```

- `Core/`: lectura de texto, detección del alfabeto, párrafos, traducción y envío a Lens.
- `App/`: icono de bandeja, tecla global y pantalla de recorte (WinForms).
- `Tests/`: `dotnet run --project Tests imagen.png` muestra la lectura y la traducción de una captura.
- `entrenamiento/`: cómo se entrenaron los modelos propios (`script.onnx`, `rare_rec.onnx` y `latin_ext_rec.onnx`).

## Componentes de terceros

| Componente | Licencia |
|---|---|
| .NET, ONNX Runtime, SkiaSharp | MIT |
| RapidOcrNet, modelos PP-OCR de PaddleOCR / RapidOCR | Apache-2.0 |
| Tesseract, tessdata_fast, indic-ocr/tessdata | Apache-2.0 |
| Leptonica | BSD-2-Clause |
| Entorno de ejecución de Visual C++ | Redistribuible de Microsoft |
