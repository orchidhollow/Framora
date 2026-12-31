namespace Framora.Services;

internal static class AnimationPrompts
{
    public static string Character(string instruction) => $$"""
        Make a production-ready sprite sheet for the single 2D character in the attached reference.
        Study the character's silhouette, face, body proportions, costume, colors, outline thickness and drawing technique.
        Draw the SAME character throughout a single seamless action cycle. Follow this action brief: {{instruction}}

        Return exactly ONE SQUARE image containing EXACTLY NINE separate full-body poses in a precise 3-column,
        3-row grid of nine equal square cells. Row-major order from top left to bottom right. Each cell must depict
        one distinct phase of the same action. Frame nine flows naturally into frame one. Anatomically articulate
        the joints, weight shift, expression and secondary motion. Maintain the same camera, facing, scale and feet baseline
        except when a motion explicitly changes them. Keep each entire silhouette inside the central 78% of its own cell.
        Use a single seamless SOLID bright green #00FF00 chroma background. If the character itself is mostly green,
        use solid magenta #FF00FF instead. All gutters and empty space must be the same color.
        No contact shadows, ground, VFX, text, numbers, labels, borders, grid lines, dividers, gradients or decorations.
        This image will be automatically cut into nine equal cells and keyed to transparency.
        """;

    public static string Guided(SpriteAction action, string instruction) => $$"""
        Draw ONE transparent RGBA PNG sprite sheet. Image 1 is the character and style reference.
        Image 2 is a timing and pose guide ONLY. Recreate each pose in the corresponding cell with
        the character from image 1. Do not copy the mannequin's colors, body markings or outline.
        Preserve the character's identity, proportions, clothing, accessories, palette and art style.
        Match the facing, joint articulation, weight shift, ground line and motion arc of each guide pose.
        Layout exactly {{action.Columns}} columns by {{action.Rows}} rows of equal square cells.
        Render exactly {{action.Count}} full-body poses in row-major order. Leave the last
        {{action.Columns * action.Rows - action.Count}} unused cells completely transparent.
        Keep all limbs and props inside their cell with margin. Use one fixed camera and scale.
        No text, borders, grid lines, shadows, checkerboard or scenery. Empty pixels must have alpha zero.
        Additional direction from the artist: {{instruction}}
        """;

    public static string Repair(string instruction, string? color) => $$"""
        Repair one frame of a 2D sprite animation. The FIRST image is the target frame. Any additional images are
        adjacent poses for reference only, in playback order before and after the target. Return ONE corrected single
        frame at the same aspect ratio as the FIRST image. Do not create a sheet, collage or comparison.
        Preserve the target character, identity, clothing, art style, palette, canvas, ground line, camera,
        and world position. Fix anatomical and outline discontinuities so this pose fits its neighbors.
        {{(color == null ? "Preserve the original background and framing." : $"Use a completely flat {color} background like the target, no shadows or labels.")}}
        The artist asks: {{instruction}}
        """;
}
