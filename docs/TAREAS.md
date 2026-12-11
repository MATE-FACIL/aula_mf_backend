# Entrega de tareas (SCRUM-65 y SCRUM-66)

El profesor publica una tarea para uno de sus grupos, el alumno matriculado la entrega (texto, un archivo o ambos) y el profesor la abre y la califica sobre 20. Vive en el módulo **Exams**, junto a las evaluaciones.

> **No confundir con SCRUM-58.** SCRUM-58 es el almacenamiento de archivos de las **lecciones** (material que sube el equipo). Esto es otra cosa: los archivos que **entregan los alumnos**. Reutiliza el mismo almacenamiento (`IFileStorage`), pero con sus propias claves y permisos.

## Reglas

| Tema | Regla |
|---|---|
| Quién publica | El profesor **asignado al grupo**. Un grupo o una tarea que no es suya responde 404, sin dar pistas de que existe. |
| Quién la ve | El alumno con matrícula **activa** en ese grupo, y solo si la tarea está **publicada**. Un borrador es invisible. |
| Qué se entrega | Texto (hasta 5000 caracteres), **un** archivo, o ambos. Al menos uno de los dos. |
| Archivo | PDF, imagen (PNG, JPG, WebP) o ZIP, de hasta **10 MB**. El tipo y el tamaño se leen del almacenamiento, nunca de lo que dice el navegador. |
| Plazo | Cada tarea tiene fecha límite. La **primera** entrega siempre se acepta; si llega tarde queda marcada como **tardía**. |
| Reenvíos | Se puede reenviar **hasta la fecha límite** y mientras no esté calificada. Cuenta la última versión; todas quedan guardadas. Una entrega tardía no se puede cambiar. |
| Nota | De 0 a 20, con un decimal, más un comentario opcional (hasta 2000 caracteres). El profesor puede corregirla. Una entrega calificada se cierra. |
| Mismo contenido | Enviar otra vez lo mismo no crea otra versión. |
| Pedidos simultáneos | Dos envíos a la vez (por ejemplo dos pestañas) dejan **una** entrega; el que pierde recibe 409. Un índice único en la base lo garantiza. |
| Borrar | Una tarea con entregas no se puede borrar ni volver a borrador (409). |

## Rutas

Todas empiezan por `/api/v1`. El identificador del alumno **nunca** va en las rutas del alumno: todo parte de la sesión.

### Profesor (`/teachers/me`)

| Método y ruta | Qué hace |
|---|---|
| `GET groups/{offeringId}/assignments` | Tareas del grupo, con cuántos entregaron y cuántos están calificados |
| `POST groups/{offeringId}/assignments` | Crea una tarea: `{ title, instructions, dueAt, isPublished }` |
| `GET assignments/{id}` | Una tarea |
| `PUT assignments/{id}` | Edita (también publica o cambia el plazo) |
| `DELETE assignments/{id}` | Borra (204); 409 si ya tiene entregas |
| `GET assignments/{id}/submissions` | Todos los alumnos del grupo con el estado de su entrega (`not_submitted`, `submitted`, `graded`) y el promedio |
| `GET assignments/{id}/submissions/{studentUserId}` | La entrega de un alumno: todas las versiones, con enlaces firmados a sus archivos |
| `PUT assignments/{id}/submissions/{studentUserId}/grade` | Califica: `{ score, feedback }` |

### Alumno (`/students/me/assignments`)

| Método y ruta | Qué hace |
|---|---|
| `GET` | Mis tareas publicadas, con su estado (`pending`, `overdue`, `submitted`, `graded`) y mi nota |
| `GET {id}` | Una tarea con sus instrucciones, mi entrega y si todavía puedo cambiarla (`canSubmit`, `notice`) |
| `POST {id}/uploads` | Permiso para subir un archivo: `{ contentType, size }`. Devuelve `fileId`, `url`, `method`, `headers` |
| `PUT {id}/submission` | Entrega o reemplaza: `{ text, fileId, fileName }` |

### Subir un archivo

1. `POST {id}/uploads` con el tipo y el tamaño. Devuelve un permiso que **vence en 15 minutos**.
2. El navegador hace `PUT` del archivo a la `url`, con los `headers` indicados. No pasa por la API.
3. `PUT {id}/submission` con el `fileId`. La API comprueba que el archivo **existe bajo la clave de ese alumno**, y que cumple el tamaño y el tipo. Si no, 400 y el archivo se borra.

**Conservar el archivo al editar solo el texto:** la entrega devuelve `file.fileId`. Si el alumno solo cambia el texto, el cliente reenvía ese mismo `fileId` y el archivo se conserva sin tocar el almacenamiento; si envía `fileId: null`, la entrega queda sin archivo. El `fileId` no es una credencial: leer el archivo exige un enlace firmado.

El alumno es parte de la clave del archivo (`assignments/{tarea}/students/{alumno}/files/{archivo}`): el `fileId` de otro alumno simplemente no existe bajo la clave del que lo intenta. Las descargas son enlaces firmados que vencen en 15 minutos, y se entregan solo al profesor de la tarea y al propio alumno.

## Códigos de error

| Código | Cuándo |
|---|---|
| 400 | Dato inválido: título, plazo, texto largo, nota fuera de 0–20, tipo o tamaño de archivo, archivo no subido |
| 404 | La tarea no es de tu grupo o no está publicada; el alumno no está matriculado; la entrega no existe |
| 409 | Entrega ya calificada, plazo vencido, entrega simultánea perdida, borrar o despublicar con entregas |
| 503 | Se pidió un permiso de subida y el ambiente no tiene almacenamiento. La entrega de **solo texto** sigue funcionando |

## Costo en la base de datos

Una tabla por concepto (`assignments`, `assignment_submissions`, `assignment_submission_versions`), con índices por grupo y plazo, por alumno, y únicos por (tarea, alumno) y (entrega, versión). Cada pantalla hace un número **fijo** de consultas, sin importar cuántas tareas o alumnos haya:

| Pantalla | Consultas |
|---|---|
| Lista de tareas del alumno | 4 |
| Detalle de una tarea | 4 |
| Entregar o reenviar | 5 |
| Tareas del grupo (profesor) | 5 |
| Entregas de una tarea | 8 |
| Una entrega con sus versiones | 6 |
| Calificar | 8 |

Incluyen la comprobación de la sesión y de los permisos. Firmar un enlace de descarga es un cálculo local, sin llamar al almacenamiento.

## Lo que hay que configurar

- **R2 (producción y staging):** agrega a `Storage__R2__AllowedContentTypes` los tipos `application/zip` y `application/x-zip-compressed` (PDF e imágenes ya están por las lecciones). `docker-compose.storage.yml` ya los trae. Y el CORS del bucket privado debe permitir `PUT` desde el origen del aula.
- **Sin almacenamiento** (como el staging actual de Render): se pueden entregar tareas **solo con texto**; pedir un permiso de subida responde 503 con un mensaje claro.
- **Subidas abandonadas:** un permiso de subida que no se usa deja, como mucho, un archivo huérfano de hasta 10 MB que cuesta almacenamiento, nunca corrección. Conviene una regla de ciclo de vida del bucket que borre los objetos de `assignments/` sin confirmar; hoy no se limpian solos.
- **Versiones anteriores:** al reemplazar un archivo, el anterior **se conserva** (es parte del historial que ve el profesor). Borrar una tarea solo es posible sin entregas, así que no deja archivos.
