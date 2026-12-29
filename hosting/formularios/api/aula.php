<?php
/**
 * Puente de correo del aula virtual (aula.matefacilacademy.org).
 *
 * El backend vive en Render, cuyo plan gratuito bloquea los puertos SMTP. Por eso llama aquí por HTTPS
 * (formularios.excelsius.biz/api/aula.php, cPanel) y este archivo solo envía el correo. Ver hosting/LEEME.md.
 *
 * Recibe un POST con JSON y dos cabeceras:
 *   X-Aula-Fecha: segundos Unix del envío
 *   X-Aula-Firma: HMAC-SHA256 en hexadecimal de «fecha.cuerpo» con la clave compartida
 * Responde {"ok":true} o {"ok":false,"error":"..."}.
 *
 * El remitente y la copia NO vienen en el pedido: se fijan en la configuración, fuera de la carpeta pública.
 */

/* /home/USUARIO/aula-correo/config.php: un nivel por encima de la carpeta del subdominio. */
define('CARPETA_PRIVADA', dirname(__DIR__, 2) . '/aula-correo');
const MAX_CUERPO = 12582912;        // 12 MB (los adjuntos viajan en base64)
const MAX_ADJUNTOS = 5;
const TOLERANCIA = 300;             // segundos de diferencia aceptados entre los relojes
const DIAS_REGISTRO = 7;            // tiempo que se recuerda un envío para no repetirlo

header('Content-Type: application/json; charset=utf-8');
header('Cache-Control: no-store');
header('X-Content-Type-Options: nosniff');

function responder(int $codigo, array $datos): void
{
    http_response_code($codigo);
    echo json_encode($datos, JSON_UNESCAPED_UNICODE);
    exit;
}

function rechazar(int $codigo, string $error): void
{
    responder($codigo, ['ok' => false, 'error' => $error]);
}

/** Texto de una sola línea: sin saltos ni caracteres de control, para que no se puedan inyectar cabeceras. */
function linea($valor, int $max): string
{
    $v = is_string($valor) ? $valor : '';
    $v = preg_replace('/[\x00-\x1F\x7F]+/u', ' ', $v) ?? '';
    return trim(mb_substr($v, 0, $max, 'UTF-8'));
}

/** Cabecera con acentos, partida en trozos de menos de 75 caracteres como pide el estándar. */
function cabecera(string $texto): string
{
    $trozos = [];
    $actual = '';
    foreach (preg_split('//u', $texto, -1, PREG_SPLIT_NO_EMPTY) ?: [] as $letra) {
        if (strlen($actual . $letra) > 42) {
            $trozos[] = $actual;
            $actual = '';
        }
        $actual .= $letra;
    }
    $trozos[] = $actual;
    return implode("\r\n ", array_map(fn(string $t): string => '=?UTF-8?B?' . base64_encode($t) . '?=', $trozos));
}

function parte(string $tipo, string $contenido, string $extra = ''): string
{
    return "Content-Type: $tipo\r\nContent-Transfer-Encoding: base64\r\n$extra\r\n" . chunk_split(base64_encode($contenido));
}

/** Solo PDF e imágenes, reconocidos por su contenido y no por el nombre. */
function tipoDeArchivo(string $contenido): ?string
{
    if (strncmp($contenido, '%PDF-', 5) === 0) return 'application/pdf';
    if (strncmp($contenido, "\xFF\xD8\xFF", 3) === 0) return 'image/jpeg';
    if (strncmp($contenido, "\x89PNG\r\n\x1A\n", 8) === 0) return 'image/png';
    return null;
}

if (($_SERVER['REQUEST_METHOD'] ?? '') !== 'POST') {
    header('Allow: POST');
    rechazar(405, 'method');
}

/* ---------- Configuración ---------- */
$config = is_file(CARPETA_PRIVADA . '/config.php') ? require CARPETA_PRIVADA . '/config.php' : null;
$clave = is_array($config) ? (string) ($config['clave'] ?? '') : '';
$remitente = is_array($config) ? (string) ($config['remitente'] ?? '') : '';
$copia = is_array($config) ? (string) ($config['copia'] ?? '') : '';
$nombreRemitente = is_array($config) ? linea($config['nombre'] ?? '', 80) : '';
$maximoPorHora = is_array($config) ? (int) ($config['maximo_por_hora'] ?? 100) : 0;
if (strlen($clave) < 32 || !filter_var($remitente, FILTER_VALIDATE_EMAIL)
    || ($copia !== '' && !filter_var($copia, FILTER_VALIDATE_EMAIL))) {
    rechazar(503, 'config');
}

/* ---------- Firma ---------- */
if ((int) ($_SERVER['CONTENT_LENGTH'] ?? 0) > MAX_CUERPO) rechazar(413, 'size');
$cuerpo = (string) file_get_contents('php://input', false, null, 0, MAX_CUERPO + 1);
if (strlen($cuerpo) > MAX_CUERPO) rechazar(413, 'size');

$fecha = (string) ($_SERVER['HTTP_X_AULA_FECHA'] ?? '');
$firma = strtolower((string) ($_SERVER['HTTP_X_AULA_FIRMA'] ?? ''));
if (!hash_equals(hash_hmac('sha256', $fecha . '.' . $cuerpo, $clave), $firma)) rechazar(401, 'signature');
if (!ctype_digit($fecha) || abs(time() - (int) $fecha) > TOLERANCIA) rechazar(401, 'expired');

/* ---------- Datos ---------- */
$d = json_decode($cuerpo, true);
if (!is_array($d)) rechazar(422, 'json');

$id = is_string($d['id'] ?? null) ? $d['id'] : '';
$para = linea($d['para'] ?? '', 254);
$nombre = linea($d['nombre'] ?? '', 150);
$asunto = linea($d['asunto'] ?? '', 200);
$texto = is_string($d['texto'] ?? null) ? $d['texto'] : '';
$html = is_string($d['html'] ?? null) ? $d['html'] : '';
$lista = is_array($d['adjuntos'] ?? null) ? array_values($d['adjuntos']) : [];

if (!preg_match('/^[A-Za-z0-9._-]{8,100}\z/', $id)) rechazar(422, 'id');
if (!filter_var($para, FILTER_VALIDATE_EMAIL)) rechazar(422, 'to');
if ($asunto === '' || $texto === '') rechazar(422, 'content');
if (count($lista) > MAX_ADJUNTOS) rechazar(422, 'attachments');

$adjuntos = [];
foreach ($lista as $a) {
    $contenido = is_array($a) && is_string($a['contenido'] ?? null) ? base64_decode($a['contenido'], true) : false;
    $tipo = is_string($contenido) ? tipoDeArchivo($contenido) : null;
    if ($tipo === null) rechazar(422, 'attachments');
    $archivo = trim((string) preg_replace('/[^A-Za-z0-9._-]+/', '-', linea($a['nombre'] ?? '', 100)), '-.');
    $adjuntos[] = [$archivo === '' ? 'adjunto' : $archivo, $tipo, $contenido];
}

/* ---------- Registro: no repetir envíos y tope por hora ----------
   Solo se guarda la huella del identificador, nunca datos de la familia. */
$registro = CARPETA_PRIVADA . '/enviados';
if (!is_dir($registro) && !@mkdir($registro, 0700) && !is_dir($registro)) rechazar(503, 'storage');
$recientes = 0;
foreach (glob($registro . '/*.txt') ?: [] as $f) {
    $edad = time() - (int) @filemtime($f);
    if ($edad > DIAS_REGISTRO * 86400) @unlink($f);
    elseif ($edad < 3600 && (int) @filesize($f) > 0) $recientes++;
}

$marca = @fopen($registro . '/' . hash('sha256', $id) . '.txt', 'c+');
if ($marca === false || !flock($marca, LOCK_EX)) rechazar(503, 'storage');
/* Si Render reintenta porque no le llegó la respuesta, el correo ya salió: se confirma sin repetirlo. */
if (stream_get_contents($marca) !== '') responder(200, ['ok' => true, 'repetido' => true]);
if ($recientes >= $maximoPorHora) rechazar(429, 'rate');

/* ---------- Mensaje ---------- */
$mezcla = 'aula-m-' . bin2hex(random_bytes(12));
$alterna = 'aula-a-' . bin2hex(random_bytes(12));

$mensaje = "--$mezcla\r\nContent-Type: multipart/alternative; boundary=\"$alterna\"\r\n\r\n"
    . "--$alterna\r\n" . parte('text/plain; charset=UTF-8', $texto);
if ($html !== '') $mensaje .= "--$alterna\r\n" . parte('text/html; charset=UTF-8', $html);
$mensaje .= "--$alterna--\r\n";
foreach ($adjuntos as [$archivo, $tipo, $contenido]) {
    $mensaje .= "--$mezcla\r\n"
        . parte("$tipo; name=\"$archivo\"", $contenido, "Content-Disposition: attachment; filename=\"$archivo\"\r\n");
}
$mensaje .= "--$mezcla--\r\n";

$cabeceras = [
    'From: ' . ($nombreRemitente === '' ? $remitente : cabecera($nombreRemitente) . " <$remitente>"),
    "Reply-To: $remitente",
    'MIME-Version: 1.0',
    "Content-Type: multipart/mixed; boundary=\"$mezcla\"",
];
/* Copia oculta para el equipo: el padre no la ve. */
if ($copia !== '' && strcasecmp($copia, $para) !== 0) $cabeceras[] = "Bcc: $copia";

$destino = $nombre === '' ? $para : cabecera($nombre) . " <$para>";
if (!mail($destino, cabecera($asunto), $mensaje, implode("\r\n", $cabeceras), '-f' . $remitente)) rechazar(500, 'mail');

fwrite($marca, 'enviado');
fflush($marca);
responder(200, ['ok' => true]);
