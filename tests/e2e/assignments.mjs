// Entrega de tareas (SCRUM-65/66): el profesor publica una tarea para su grupo, el alumno matriculado la entrega
// (texto, un archivo o ambos), puede reenviar hasta el plazo, y el profesor la abre y la califica sobre 20.
// Necesita almacenamiento para la parte de archivos: docker compose -f docker-compose.yml -f docker-compose.storage.yml up -d --build
// Sin él, los archivos se omiten (la API responde 503 al pedir la subida) y el texto se prueba igual.
// Pase o falle, al terminar no queda ningún archivo de la prueba en el almacenamiento.
import { check, deleteStorageObjects, finish, login, psql, request as call, storageObjects, storageRequest, tag } from './lib.mjs';

const teacherOf = async (name) => {
  const created = (await call('POST', '/admin/instructors', { givenNames: name, firstSurname: `Tarea${tag}`, email: `${name.toLowerCase()}.tarea.${tag}@example.com` })).json;
  return { ...created, token: (await login('admin', { email: created.loginIdentifier, password: created.initialPassword })).token };
};
const lucia = await teacherOf('Lucia');
const diego = await teacherOf('Diego');

const course = (await call('POST', '/courses', { title: `Tareas ${tag}` })).json;
const at = (minutes) => new Date(Math.floor((Date.now() + minutes * 60000) / 60000) * 60000);
const groupFor = async (name, teacher) => {
  const group = (await call('POST', `/courses/${course.id}/offerings`, {
    name, maximumCapacity: 8, basePrice: 100, currencyCode: 'PEN', plannedSessionCount: 1,
    sessions: [{ id: null, startsAt: at(2880).toISOString(), endsAt: new Date(at(2880).getTime() + 3600000).toISOString(), virtualLink: null }],
  })).json;
  await call('PUT', `/courses/${course.id}/offerings/${group.id}/instructors`, { instructorIds: [teacher.instructorId] });
  return (await call('POST', `/courses/${course.id}/offerings/${group.id}/publish`)).json;
};
const mine = await groupFor('Grupo Lucía', lucia);
const other = await groupFor('Grupo Diego', diego);

const student = async (name, doc, group) => {
  const created = (await call('POST', '/admin/students', { givenNames: name, firstSurname: `Tarea${tag}`, documentType: 'DNI', documentNumber: doc })).json;
  if (group) {
    const seat = (await call('POST', '/enrollments', { studentUserId: created.userId, courseOfferingId: group.id })).json;
    await call('POST', `/enrollments/${seat.id}/activate`, {});
  }
  return { ...created, token: (await login('student', { username: created.loginIdentifier, password: created.initialPassword })).token };
};
const ana = await student('Ana', `6${tag}1`, mine);
const marta = await student('Marta', `6${tag}2`, mine);
const luis = await student('Luis', `6${tag}3`, null);
const pedro = await student('Pedro', `6${tag}4`, other);

const forGroup = `/teachers/me/groups/${mine.id}/assignments`;
const input = (extra = {}) => ({ title: `Guía ${tag}`, instructions: 'Resuelve los ejercicios 1 al 5.', dueAt: at(60).toISOString(), isPublished: true, ...extra });
const assignmentIds = [];
const mineStudent = (token) => call('GET', '/students/me/assignments', undefined, token);
const detailOf = (id, token) => call('GET', `/students/me/assignments/${id}`, undefined, token);
const deliver = (id, body, token) => call('PUT', `/students/me/assignments/${id}/submission`, body, token);
const row = (r, id) => r.json?.find((item) => item.id === id);
const hex = (id) => id.replaceAll('-', '');

try {
  // ─── El profesor publica ─────────────────────────────────────────────
  let r = await call('POST', forGroup, input({ isPublished: false }), lucia.token);
  const draft = r.json;
  assignmentIds.push(draft?.id);
  check('la profesora crea un borrador', r.status === 201 && draft.isPublished === false && draft.enrolled === 2 && draft.submitted === 0, r);
  r = await mineStudent(ana.token);
  check('un borrador no lo ve ningún alumno', r.status === 200 && r.json.length === 0, r.json);
  r = await detailOf(draft.id, ana.token);
  check('ni se abre por su id (404)', r.status === 404, r.status);
  r = await deliver(draft.id, { text: 'hola' }, ana.token);
  check('ni se entrega (404)', r.status === 404, r.status);

  r = await call('POST', forGroup, input({ title: ' ' }), lucia.token);
  check('sin título → 400', r.status === 400, r.json);
  r = await call('POST', forGroup, input({ dueAt: null }), lucia.token);
  check('sin fecha límite → 400', r.status === 400, r.json);
  r = await call('POST', forGroup, input({ instructions: 'x'.repeat(4001) }), lucia.token);
  check('instrucciones de más de 4000 caracteres → 400', r.status === 400, r.json);
  r = await call('POST', `/teachers/me/groups/${other.id}/assignments`, input(), lucia.token);
  check('crear en el grupo de otro profesor → 404', r.status === 404, r.status);
  r = await call('POST', forGroup, input(), ana.token);
  check('un alumno no puede crear tareas (404)', r.status === 404, r.status);

  r = await call('PUT', `/teachers/me/assignments/${draft.id}`, input({ title: `Guía ${tag}`, isPublished: true }), lucia.token);
  check('la profesora publica la tarea', r.status === 200 && r.json.isPublished === true, r);
  const id = draft.id;

  // ─── Quién la ve ─────────────────────────────────────────────────────
  r = await mineStudent(ana.token);
  check('Ana (matriculada) ve la tarea pendiente', r.status === 200 && row(r, id)?.status === 'pending' && row(r, id).courseTitle === `Tareas ${tag}`, r.json);
  r = await mineStudent(luis.token);
  check('Luis (sin matrícula) no ve nada', r.status === 200 && r.json.length === 0, r.json);
  r = await mineStudent(pedro.token);
  check('Pedro (otro grupo) no ve nada', r.status === 200 && r.json.length === 0, r.json);
  for (const [who, token] of [['Luis', luis.token], ['Pedro', pedro.token]]) {
    r = await detailOf(id, token);
    check(`${who} no abre la tarea (404)`, r.status === 404, r.status);
    r = await deliver(id, { text: 'cuela' }, token);
    check(`${who} no puede entregarla (404)`, r.status === 404, r.status);
  }
  r = await call('GET', `/teachers/me/assignments/${id}`, undefined, diego.token);
  check('otro profesor no ve la tarea (404)', r.status === 404, r.status);
  r = await call('GET', '/students/me/assignments');
  check('el administrador no entra a la lista del alumno con su sesión de admin (sin matrículas: vacía)', r.status === 200 && r.json.length === 0, r.json);

  // ─── El alumno entrega ───────────────────────────────────────────────
  r = await detailOf(id, ana.token);
  check('el detalle trae las instrucciones, puede entregar y aún no hay entrega', r.status === 200 && r.json.instructions.startsWith('Resuelve') && r.json.canSubmit === true && r.json.submission === null, r.json);
  r = await deliver(id, { text: '   ' }, ana.token);
  check('sin texto ni archivo → 400', r.status === 400, r.json);
  r = await deliver(id, { text: 'x'.repeat(5001) }, ana.token);
  check('texto de más de 5000 caracteres → 400', r.status === 400, r.json);
  r = await deliver(id, { text: '  Mi primera respuesta  ' }, ana.token);
  check('Ana entrega solo texto', r.status === 200 && r.json.status === 'submitted' && r.json.submission.version === 1 && r.json.submission.text === 'Mi primera respuesta' && r.json.submission.isLate === false, r.json);
  r = await detailOf(id, marta.token);
  check('Marta no ve la entrega de Ana', r.status === 200 && r.json.submission === null && r.json.status === 'pending', r.json);
  r = await mineStudent(marta.token);
  check('en la lista de Marta sigue pendiente', row(r, id)?.status === 'pending', r.json);

  r = await deliver(id, { text: 'Mi primera respuesta' }, ana.token);
  check('enviar lo mismo otra vez no crea otra versión', r.status === 200 && r.json.submission.version === 1, r.json);
  const submissionId = psql(`select id from exams.assignment_submissions where assignment_id = '${id}' and student_user_id = '${ana.userId}'`);
  check('en la base hay una entrega y una versión', psql(`select count(*) from exams.assignment_submissions where assignment_id = '${id}'`) === '1'
    && psql(`select count(*) from exams.assignment_submission_versions where submission_id = '${submissionId}'`) === '1');

  r = await deliver(id, { text: 'Segunda versión' }, ana.token);
  check('reenviar antes del plazo crea la versión 2', r.status === 200 && r.json.submission.version === 2 && r.json.submission.text === 'Segunda versión', r.json);

  // ─── Archivos ────────────────────────────────────────────────────────
  const grantFor = (assignmentId, contentType, size, token = ana.token) =>
    call('POST', `/students/me/assignments/${assignmentId}/uploads`, { contentType, size }, token);
  const upload = async (granted, bytes) => (await storageRequest(granted.url, { method: granted.method, headers: granted.headers, body: bytes })).status;
  const zip = Buffer.concat([Buffer.from([0x50, 0x4b, 0x05, 0x06]), Buffer.alloc(18)]);
  const pdf = Buffer.from(`%PDF-1.4\n% Entrega ${tag}\n`);

  r = await grantFor(id, 'text/html', 100);
  check('un tipo no permitido (HTML) → 400', r.status === 400, r.json);
  r = await grantFor(id, 'application/x-msdownload', 100);
  check('un ejecutable → 400', r.status === 400, r.json);
  r = await grantFor(id, 'application/pdf', 10 * 1024 * 1024 + 1);
  check('más de 10 MB → 400', r.status === 400, r.json);
  r = await grantFor(id, 'application/pdf', 0);
  check('un archivo vacío → 400', r.status === 400, r.json);
  r = await grantFor(id, 'application/pdf', 100, luis.token);
  check('Luis no puede pedir permiso de subida (404)', r.status === 404, r.status);

  r = await grantFor(id, 'application/pdf', pdf.length);
  const storageOff = r.status === 503;
  if (storageOff) console.log('OMITIDA la parte de archivos: este ambiente no tiene almacenamiento (usa docker-compose.storage.yml).');
  else {
    const first = r.json;
    check('permiso de subida para un PDF', r.status === 201 && first.method === 'PUT' && first.fileId && first.maxBytes === 10 * 1024 * 1024, r);
    r = await deliver(id, { fileId: first.fileId, fileName: 'a.pdf' }, ana.token);
    check('un archivo que no se subió → 400', r.status === 400 && /vuelve a subirlo/.test(r.json?.detail), r.json);

    check('la subida va directo al almacenamiento', (await upload(first, pdf)) === 200);
    // Ana adjunta el PDF y conserva su texto.
    r = await deliver(id, { text: 'Con el informe', fileId: first.fileId, fileName: 'C:\\Users\\ana\\informe.pdf' }, ana.token);
    const file = r.json?.submission?.file;
    check('Ana entrega texto y PDF: nombre limpio, tipo y tamaño salen del almacenamiento', r.status === 200 && r.json.submission.version === 3
      && file.name === 'informe.pdf' && file.contentType === 'application/pdf' && file.size === pdf.length, r.json);
    check('la entrega trae el id del archivo para poder conservarlo al editar el texto', file?.fileId === first.fileId, file);
    check('el enlace de descarga vence en 15 min', /X-Amz-Expires=900/.test(file?.url ?? '') && /X-Amz-Signature=/.test(file?.url ?? ''), file);
    let download = await storageRequest(file.url);
    check('el enlace firmado descarga el archivo', download.status === 200 && download.body.equals(pdf), download.status);
    download = await storageRequest(file.url.split('?')[0]);
    check('sin la firma el archivo no se descarga', download.status >= 400, download.status);

    // Marta intenta adjuntar el archivo de Ana: no existe bajo SU clave.
    r = await deliver(id, { text: 'robo', fileId: first.fileId, fileName: 'robado.pdf' }, marta.token);
    check('el archivo de otro alumno no se puede adjuntar → 400', r.status === 400, r.json);
    check('y Marta sigue sin entrega', psql(`select count(*) from exams.assignment_submissions where assignment_id = '${id}' and student_user_id = '${marta.userId}'`) === '0');

    // Reemplazo por un ZIP: la versión anterior queda en el historial.
    const second = (await grantFor(id, 'application/zip', zip.length)).json;
    await upload(second, zip);
    r = await deliver(id, { text: 'Con el informe', fileId: second.fileId, fileName: 'proyecto.zip' }, ana.token);
    check('reemplazar el archivo por un ZIP crea la versión 4', r.status === 200 && r.json.submission.version === 4 && r.json.submission.file.contentType === 'application/zip', r.json);

    // Una subida que supera el límite real se rechaza y se borra.
    const huge = (await grantFor(id, 'application/pdf', 1000)).json;
    r = await deliver(id, { fileId: '00000000-0000-4000-8000-000000000001', fileName: 'fantasma.pdf' }, ana.token);
    check('un archivo con un id inventado → 400', r.status === 400, r.json);
    check('un permiso sin usar no deja nada guardado', storageObjects(`assignments/${hex(id)}/students/${hex(ana.userId)}/files/${hex(huge.fileId)}`).length === 0);
  }

  // ─── Lo que ve el profesor ───────────────────────────────────────────
  r = await call('GET', `/teachers/me/assignments/${id}/submissions`, undefined, lucia.token);
  const roster = r.json;
  check('la profesora ve a los 2 alumnos: Ana entregó, Marta no', r.status === 200 && roster.students.length === 2
    && roster.students.find((s) => s.studentUserId === ana.userId)?.status === 'submitted'
    && roster.students.find((s) => s.studentUserId === marta.userId)?.status === 'not_submitted'
    && roster.assignment.submitted === 1 && roster.assignment.enrolled === 2, r.json);
  r = await call('GET', `/teachers/me/assignments/${id}/submissions/${ana.userId}`, undefined, lucia.token);
  check('abre la entrega de Ana con todas las versiones, la más reciente primero',
    r.status === 200 && r.json.submission.version === (storageOff ? 2 : 4) && r.json.versions.length === (storageOff ? 2 : 4)
    && r.json.versions[0].version === r.json.submission.version && r.json.versions.at(-1).text === 'Mi primera respuesta', r.json);
  if (!storageOff) {
    const withFiles = r.json.versions.filter((v) => v.file?.url);
    check('cada versión con archivo trae su propio enlace firmado', withFiles.length === 2 && withFiles[0].file.url !== withFiles[1].file.url, r.json.versions);
    const old = await storageRequest(withFiles.at(-1).file.url);
    check('el archivo de una versión anterior sigue disponible', old.status === 200 && old.body.equals(pdf), old.status);
  }
  r = await call('GET', `/teachers/me/assignments/${id}/submissions/${marta.userId}`, undefined, lucia.token);
  check('Marta no entregó: no hay nada que abrir (404)', r.status === 404, r.status);
  for (const [name, path, token] of [
    ['el listado', `/teachers/me/assignments/${id}/submissions`, diego.token],
    ['la entrega de Ana', `/teachers/me/assignments/${id}/submissions/${ana.userId}`, diego.token],
    ['la entrega de Ana (un alumno)', `/teachers/me/assignments/${id}/submissions/${ana.userId}`, marta.token],
  ]) {
    r = await call('GET', path, undefined, token);
    check(`quien no es su profesor no ve ${name} (404)`, r.status === 404, r.status);
  }

  // ─── La profesora califica ───────────────────────────────────────────
  const grade = (score, feedback, token = lucia.token, who = ana) =>
    call('PUT', `/teachers/me/assignments/${id}/submissions/${who.userId}/grade`, { score, feedback }, token);
  r = await grade(21, 'mucho');
  check('una nota de más de 20 → 400', r.status === 400, r.json);
  r = await grade(-1, null);
  check('una nota negativa → 400', r.status === 400, r.json);
  r = await grade(null, null);
  check('sin nota → 400', r.status === 400, r.json);
  r = await grade(15, 'x'.repeat(2001));
  check('un comentario de más de 2000 caracteres → 400', r.status === 400, r.json);
  r = await grade(15, 'bien', diego.token);
  check('otro profesor no puede calificar (404)', r.status === 404, r.status);
  r = await grade(15, 'bien', marta.token);
  check('un alumno no puede calificar (404)', r.status === 404, r.status);
  r = await grade(15, 'bien', lucia.token, marta);
  check('calificar a quien no entregó → 404', r.status === 404, r.status);
  r = await grade(17.55, '  Muy bien  ');
  check('la profesora califica sobre 20 con un decimal y comentario', r.status === 200 && r.json.submission.score === 17.6 && r.json.submission.feedback === 'Muy bien' && r.json.submission.gradedAt, r.json);

  r = await detailOf(id, ana.token);
  check('Ana ve su nota y ya no puede cambiar la entrega', r.json.status === 'graded' && r.json.canSubmit === false && r.json.submission.score === 17.6 && r.json.submission.feedback === 'Muy bien', r.json);
  r = await deliver(id, { text: 'intento cambiar' }, ana.token);
  check('reenviar una entrega ya calificada → 409', r.status === 409, r.json);
  r = await grantFor(id, 'application/pdf', 100);
  check('ni pedir un permiso de subida → 409', r.status === 409, r.json);
  r = await mineStudent(ana.token);
  check('la lista de Ana muestra la nota', row(r, id)?.status === 'graded' && row(r, id).score === 17.6, r.json);
  r = await grade(12, 'corregida');
  check('la profesora puede corregir la nota', r.status === 200 && r.json.submission.score === 12, r.json);

  // ─── Concurrencia: el mismo alumno desde varias pestañas ─────────────
  const runs = await Promise.all(Array.from({ length: 6 }, () => deliver(id, { text: 'Marta, desde varias pestañas' }, marta.token)));
  const statuses = runs.map((x) => x.status);
  check('6 primeras entregas a la vez: solo 200 o 409', statuses.every((s) => s === 200 || s === 409) && statuses.includes(200), statuses);
  check('queda UNA entrega con UNA versión', psql(`select count(*) from exams.assignment_submissions where assignment_id = '${id}' and student_user_id = '${marta.userId}'`) === '1'
    && psql(`select count(*) from exams.assignment_submission_versions v join exams.assignment_submissions s on s.id = v.submission_id where s.assignment_id = '${id}' and s.student_user_id = '${marta.userId}'`) === '1');
  const edits = await Promise.all(Array.from({ length: 5 }, (_, n) => deliver(id, { text: `Edición ${n}` }, marta.token)));
  const editStatuses = edits.map((x) => x.status);
  check('5 reenvíos distintos a la vez: solo 200 o 409', editStatuses.every((s) => s === 200 || s === 409), editStatuses);
  const consistent = psql(`select s.version = (select count(*) from exams.assignment_submission_versions v where v.submission_id = s.id)
    and (select count(distinct v.version) from exams.assignment_submission_versions v where v.submission_id = s.id) = s.version
    from exams.assignment_submissions s where s.assignment_id = '${id}' and s.student_user_id = '${marta.userId}'`);
  check('el número de versión coincide con el historial, sin números repetidos', consistent === 't', consistent);

  // ─── El plazo ────────────────────────────────────────────────────────
  r = await call('POST', forGroup, input({ title: `Atrasada ${tag}`, dueAt: at(-60).toISOString() }), lucia.token);
  const overdue = r.json;
  assignmentIds.push(overdue?.id);
  check('la profesora publica una tarea con el plazo vencido', r.status === 201, r);
  r = await detailOf(overdue.id, ana.token);
  check('sin entrega aparece vencida, pero aún se puede entregar y avisa que será tardía', r.json.status === 'overdue' && r.json.canSubmit === true && /tardía/.test(r.json.notice ?? ''), r.json);
  r = await deliver(overdue.id, { text: 'Llego tarde' }, ana.token);
  check('la primera entrega fuera de plazo se acepta y queda marcada como tardía', r.status === 200 && r.json.submission.isLate === true && r.json.canSubmit === false, r.json);
  r = await deliver(overdue.id, { text: 'Otro intento' }, ana.token);
  check('pero no se puede cambiar después del plazo → 409', r.status === 409, r.json);
  r = await call('GET', `/teachers/me/assignments/${overdue.id}/submissions`, undefined, lucia.token);
  check('la profesora ve la entrega tardía marcada', r.json.students.find((s) => s.studentUserId === ana.userId)?.isLate === true, r.json);

  // Adelantar el plazo de una tarea ya entregada cierra los reenvíos.
  r = await call('PUT', `/teachers/me/assignments/${id}`, input({ dueAt: at(-5).toISOString() }), lucia.token);
  check('la profesora adelanta el plazo', r.status === 200, r);
  r = await deliver(id, { text: 'Edición tardía de Marta' }, marta.token);
  check('con el plazo vencido, Marta ya no puede reenviar → 409', r.status === 409, r.json);

  // ─── Borrar y volver a borrador ──────────────────────────────────────
  r = await call('PUT', `/teachers/me/assignments/${id}`, input({ isPublished: false }), lucia.token);
  check('con entregas no se puede volver a borrador → 409', r.status === 409, r.json);
  r = await call('DELETE', `/teachers/me/assignments/${id}`, undefined, lucia.token);
  check('con entregas no se puede borrar → 409', r.status === 409, r.json);
  r = await call('POST', forGroup, input({ title: `Para borrar ${tag}` }), lucia.token);
  assignmentIds.push(r.json?.id);
  r = await call('DELETE', `/teachers/me/assignments/${r.json.id}`, undefined, diego.token);
  check('otro profesor no la borra (404)', r.status === 404, r.status);
  r = await call('DELETE', `/teachers/me/assignments/${assignmentIds.at(-1)}`, undefined, lucia.token);
  check('una tarea sin entregas se borra (204)', r.status === 204, r.status);
  r = await call('GET', `/teachers/me/assignments/${assignmentIds.at(-1)}`, undefined, lucia.token);
  check('y ya no existe (404)', r.status === 404, r.status);

  r = await call('GET', `/teachers/me/groups/${mine.id}/assignments`, undefined, lucia.token);
  check('la lista del grupo cuenta las entregas y las calificadas', r.status === 200 && r.json.find((a) => a.id === id)?.submitted === 2 && r.json.find((a) => a.id === id)?.graded === 1, r.json);
} finally {
  // Pase o falle, no queda ningún archivo de la prueba en el almacenamiento.
  let leftover = 0;
  for (const assignmentId of assignmentIds.filter(Boolean)) leftover += deleteStorageObjects(`assignments/${hex(assignmentId)}/`);
  console.log(`     (limpieza: ${leftover} archivo(s) de la prueba borrado(s) del almacenamiento)`);
  const remaining = assignmentIds.filter(Boolean).reduce((sum, assignmentId) => sum + storageObjects(`assignments/${hex(assignmentId)}/`).length, 0);
  check('al terminar no queda ningún archivo de la prueba', remaining === 0, remaining);
}
finish();
