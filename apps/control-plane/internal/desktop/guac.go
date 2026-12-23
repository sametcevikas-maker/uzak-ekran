package desktop

import (
	"bufio"
	"errors"
	"fmt"
	"io"
	"strconv"
	"strings"
	"unicode/utf8"
)

// The Guacamole protocol, as far as the gateway needs it: instructions are
// lists of length-prefixed UTF-8 strings, "6.select,3.rdp;", the length
// counting code points, not bytes.
// https://guacamole.apache.org/doc/gug/guacamole-protocol.html

// maxInstruction bounds one instruction, in bytes. guacd splits images and
// sound into blobs of a few kilobytes and refuses instructions over 32 KB.
const maxInstruction = 64 * 1024

var errBadInstruction = errors.New("malformed Guacamole instruction")

// encodeInstruction formats one instruction.
func encodeInstruction(opcode string, args ...string) []byte {
	var b strings.Builder
	element := func(s string) {
		b.WriteString(strconv.Itoa(utf8.RuneCountInString(s)))
		b.WriteByte('.')
		b.WriteString(s)
	}
	element(opcode)
	for _, a := range args {
		b.WriteByte(',')
		element(a)
	}
	b.WriteByte(';')
	return []byte(b.String())
}

// instructionReader splits a stream into instructions.
type instructionReader struct {
	r *bufio.Reader
}

func newInstructionReader(r io.Reader) *instructionReader {
	return &instructionReader{r: bufio.NewReaderSize(r, 32*1024)}
}

// next returns the next instruction, as it was sent and split into its
// elements (the opcode first).
func (ir *instructionReader) next() (raw []byte, elements []string, err error) {
	for {
		length := 0
		digits := 0
		for {
			c, err := ir.r.ReadByte()
			if err != nil {
				if err == io.EOF && len(raw) > 0 {
					err = io.ErrUnexpectedEOF
				}
				return nil, nil, err
			}
			raw = append(raw, c)
			if c == '.' && digits > 0 {
				break
			}
			if c < '0' || c > '9' || digits >= 6 {
				return nil, nil, errBadInstruction
			}
			length = length*10 + int(c-'0')
			digits++
		}
		start := len(raw)
		for i := 0; i < length; i++ {
			r, size, err := ir.r.ReadRune()
			if err != nil {
				if err == io.EOF {
					err = io.ErrUnexpectedEOF
				}
				return nil, nil, err
			}
			if r == utf8.RuneError && size == 1 {
				return nil, nil, errBadInstruction
			}
			raw = utf8.AppendRune(raw, r)
			if len(raw) > maxInstruction {
				return nil, nil, errBadInstruction
			}
		}
		elements = append(elements, string(raw[start:]))
		c, err := ir.r.ReadByte()
		if err != nil {
			if err == io.EOF {
				err = io.ErrUnexpectedEOF
			}
			return nil, nil, err
		}
		raw = append(raw, c)
		switch c {
		case ',':
		case ';':
			return raw, elements, nil
		default:
			return nil, nil, errBadInstruction
		}
	}
}

// buffered says whether more bytes already arrived, so that a caller can
// collect instructions into one message without waiting for the network.
func (ir *instructionReader) buffered() bool { return ir.r.Buffered() > 0 }

// expect reads the next instruction and requires its opcode.
func (ir *instructionReader) expect(opcode string) ([]string, error) {
	_, elements, err := ir.next()
	if err != nil {
		return nil, fmt.Errorf("waiting for %q from guacd: %w", opcode, err)
	}
	if elements[0] == "error" && len(elements) > 1 {
		return nil, fmt.Errorf("guacd refused the connection: %s", elements[1])
	}
	if elements[0] != opcode {
		return nil, fmt.Errorf("guacd sent %q instead of %q", elements[0], opcode)
	}
	return elements[1:], nil
}

// clientInfo is what the browser can show and play.
type clientInfo struct {
	Width, Height, DPI  int
	Audio, Video, Image []string
	Timezone            string
}

// handshake starts an RDP connection on a fresh guacd connection. params are
// guacd's connection parameters by name; the ones guacd does not list are
// left out, so a newer or older guacd still works. It returns the ID of the
// connection.
func handshake(w io.Writer, ir *instructionReader, info clientInfo, params map[string]string) (string, error) {
	if _, err := w.Write(encodeInstruction("select", "rdp")); err != nil {
		return "", err
	}
	names, err := ir.expect("args")
	if err != nil {
		return "", err
	}
	values := make([]string, len(names))
	for i, name := range names {
		if i == 0 && strings.HasPrefix(name, "VERSION_") {
			values[i] = name // speak whatever version guacd speaks
			continue
		}
		values[i] = params[name]
	}
	var out []byte
	out = append(out, encodeInstruction("size", strconv.Itoa(info.Width), strconv.Itoa(info.Height), strconv.Itoa(info.DPI))...)
	out = append(out, encodeInstruction("audio", info.Audio...)...)
	out = append(out, encodeInstruction("video", info.Video...)...)
	out = append(out, encodeInstruction("image", info.Image...)...)
	if info.Timezone != "" {
		out = append(out, encodeInstruction("timezone", info.Timezone)...)
	}
	out = append(out, encodeInstruction("connect", values...)...)
	if _, err := w.Write(out); err != nil {
		return "", err
	}
	ready, err := ir.expect("ready")
	if err != nil {
		return "", err
	}
	if len(ready) == 0 || ready[0] == "" {
		return "", errBadInstruction
	}
	return ready[0], nil
}
