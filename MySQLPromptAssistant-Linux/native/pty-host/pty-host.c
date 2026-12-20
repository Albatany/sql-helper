/*
 * mysql-pty-host: runs one program on a real pseudo-terminal and relays it
 * over stdin/stdout. It knows nothing about MySQL or SQL.
 *
 * Usage: mysql-pty-host ROWS COLS PROGRAM [ARG...]
 *
 * Frames in both directions: 1 byte type, 4 bytes big-endian length, payload.
 *   host -> helper  'I' bytes to type into the terminal
 *                   'R' u16 rows, u16 cols (big-endian)
 *                   'Q' state query, empty payload
 *   helper -> host  'O' terminal output
 *                   'T' 1 byte: bit0 line editor active (ICANON off)
 *                               bit1 typed bytes not yet consumed by the child
 *                   'X' 1 byte exit code (128+N if killed by signal N)
 *                   'E' text: the program could not be started
 * A 'T' frame is sent after all output and input that preceded its 'Q'.
 *
 * EOF on stdin means the host is gone: the terminal modes found at startup are
 * restored if the terminal is still raw, and closing the PTY hangs up the child.
 */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <pty.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/signalfd.h>
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>

#define MAX_FRAME (1u << 20)

static int tty_fd = -1;
static struct termios saved;

/* cfmakeraw() clears OPOST and ISIG together; a shell's line editor does not.
 * Checking for that avoids undoing modes somebody else has set since. */
static void restore_terminal(void)
{
    struct termios now;
    if (tty_fd < 0 || tcgetattr(tty_fd, &now) != 0)
        return;
    if (!(now.c_oflag & OPOST) && !(now.c_lflag & (ISIG | ICANON)))
        tcsetattr(tty_fd, TCSANOW, &saved);
}

static void write_all(int fd, const void *data, size_t n)
{
    const char *p = data;
    while (n > 0) {
        ssize_t w = write(fd, p, n);
        if (w < 0) {
            if (errno == EINTR)
                continue;
            restore_terminal(); /* host has gone away */
            exit(1);
        }
        p += w;
        n -= (size_t)w;
    }
}

static void send_frame(char type, const void *data, uint32_t n)
{
    unsigned char h[5] = { (unsigned char)type, (unsigned char)(n >> 24), (unsigned char)(n >> 16),
                           (unsigned char)(n >> 8), (unsigned char)n };
    write_all(STDOUT_FILENO, h, sizeof h);
    write_all(STDOUT_FILENO, data, n);
}

/* Returns 0 when there is nothing more to read for now, -1 when the PTY is closed. */
static int relay_output(int master)
{
    char buf[16384];
    for (;;) {
        ssize_t n = read(master, buf, sizeof buf);
        if (n > 0)
            send_frame('O', buf, (uint32_t)n);
        else if (n == 0 || errno != EINTR)
            return n < 0 && errno == EAGAIN ? 0 : -1;
    }
}

/* Not atoi(): glibc 2.38+ maps it to a symbol that Debian 12 does not have. */
static unsigned short parse_size(const char *s)
{
    unsigned v = 0;
    while (*s >= '0' && *s <= '9' && v < 6000)
        v = v * 10 + (unsigned)(*s++ - '0');
    return (unsigned short)v;
}

static void send_state(int master)
{
    unsigned char state = 0;
    struct termios t;
    int queued = 0;
    int slave = ioctl(master, TIOCGPTPEER, O_RDONLY | O_NOCTTY | O_CLOEXEC);

    if (tcgetattr(master, &t) == 0 && !(t.c_lflag & ICANON))
        state |= 1;
    /* If the queue cannot be inspected, report it as non-empty: the host then refuses. */
    if (slave < 0 || ioctl(slave, FIONREAD, &queued) != 0 || queued > 0)
        state |= 2;
    if (slave >= 0)
        close(slave);
    send_frame('T', &state, 1);
}

int main(int argc, char **argv)
{
    static unsigned char in[MAX_FRAME + 5];
    size_t have = 0, sent = 0; /* bytes in `in`; bytes of the current 'I' frame already written */
    struct winsize ws = { 0 };
    int master, err_pipe[2], child_errno = 0, status = 0;
    sigset_t chld, old;
    pid_t child;

    if (argc < 4) {
        fprintf(stderr, "usage: %s ROWS COLS PROGRAM [ARG...]\n", argv[0]);
        return 2;
    }
    ws.ws_row = parse_size(argv[1]);
    ws.ws_col = parse_size(argv[2]);

    tty_fd = open("/dev/tty", O_RDWR | O_CLOEXEC);
    if (tty_fd >= 0 && tcgetattr(tty_fd, &saved) != 0) {
        close(tty_fd);
        tty_fd = -1;
    }
    signal(SIGPIPE, SIG_IGN);
    signal(SIGTTOU, SIG_IGN); /* restoring modes must work from the background too */
    sigemptyset(&chld);
    sigaddset(&chld, SIGCHLD);
    sigprocmask(SIG_BLOCK, &chld, &old);

    if (pipe2(err_pipe, O_CLOEXEC) != 0) {
        perror("pipe2");
        return 1;
    }
    child = forkpty(&master, NULL, tty_fd >= 0 ? &saved : NULL, &ws);
    if (child < 0) {
        perror("forkpty");
        return 1;
    }
    if (child == 0) {
        sigset_t none;
        for (int s = 1; s < NSIG; s++)
            signal(s, SIG_DFL);
        sigemptyset(&none);
        sigprocmask(SIG_SETMASK, &none, NULL);
        execvp(argv[3], argv + 3);
        child_errno = errno;
        if (write(err_pipe[1], &child_errno, sizeof child_errno) < 0)
            _exit(126);
        _exit(127);
    }
    close(err_pipe[1]);
    if (read(err_pipe[0], &child_errno, sizeof child_errno) == (ssize_t)sizeof child_errno) {
        const char *why = strerror(child_errno);
        waitpid(child, NULL, 0);
        send_frame('E', why, (uint32_t)strlen(why));
        return 127;
    }
    close(err_pipe[0]);
    fcntl(master, F_SETFD, FD_CLOEXEC);
    fcntl(master, F_SETFL, O_NONBLOCK);

    int sfd = signalfd(-1, &chld, SFD_CLOEXEC);
    int exited = 0;
    int blocked = 0; /* the PTY refused input; wait for POLLOUT before taking more */

    for (;;) {
        struct pollfd p[3] = {
            { .fd = master, .events = (short)(POLLIN | (blocked ? POLLOUT : 0)) },
            { .fd = blocked ? -1 : STDIN_FILENO, .events = POLLIN },
            { .fd = exited ? -1 : sfd, .events = POLLIN },
        };
        /* After the child exits, its last output can still be on its way through the kernel. */
        int ready = poll(p, 3, exited ? 200 : -1);
        if (ready < 0) {
            if (errno == EINTR)
                continue;
            break;
        }
        int closed = 0;
        if (p[0].revents & (POLLIN | POLLHUP | POLLERR))
            closed = relay_output(master) < 0;
        if (p[2].revents)
            exited = 1;
        if (closed || (exited && ready == 0)) {
            while (waitpid(child, &status, 0) < 0 && errno == EINTR)
                ;
            unsigned char code = (unsigned char)(WIFSIGNALED(status) ? 128 + WTERMSIG(status) : WEXITSTATUS(status));
            send_frame('X', &code, 1);
            return 0;
        }
        if (p[1].revents) {
            ssize_t n = read(STDIN_FILENO, in + have, sizeof in - have);
            if (n == 0 || (n < 0 && errno != EINTR)) {
                restore_terminal();
                return 0;
            }
            if (n > 0)
                have += (size_t)n;
        }
        blocked = 0;
        while (have >= 5) {
            uint32_t len = (uint32_t)in[1] << 24 | (uint32_t)in[2] << 16 | (uint32_t)in[3] << 8 | in[4];
            if (len > MAX_FRAME) {
                fprintf(stderr, "frame too large\n");
                restore_terminal();
                return 1;
            }
            if (have < 5 + (size_t)len)
                break;
            if (in[0] == 'I') {
                while (sent < len) {
                    ssize_t w = write(master, in + 5 + sent, len - sent);
                    if (w > 0)
                        sent += (size_t)w;
                    else if (w < 0 && errno == EINTR)
                        continue;
                    else if (w < 0 && errno != EAGAIN)
                        sent = len; /* child is gone; its exit is reported above */
                    else
                        break;
                }
                if (sent < len) {
                    blocked = 1;
                    break;
                }
                sent = 0;
            } else if (in[0] == 'R' && len == 4) {
                ws.ws_row = (unsigned short)(in[5] << 8 | in[6]);
                ws.ws_col = (unsigned short)(in[7] << 8 | in[8]);
                ioctl(master, TIOCSWINSZ, &ws);
            } else if (in[0] == 'Q') {
                relay_output(master);
                send_state(master);
            }
            have -= 5 + (size_t)len;
            memmove(in, in + 5 + len, have);
        }
    }
    restore_terminal();
    return 1;
}
