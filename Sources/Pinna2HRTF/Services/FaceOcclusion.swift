import SceneKit
import simd

@MainActor
struct FaceOcclusion {
    enum Visibility { case visible, hidden, uncertain }

    private static let cellSize = 4.0
    private static let edgeTolerance: Float = 0.001
    private static let depthTolerance: Float = 0.0001
    private static let thinTriangleLimit: Float = 0.0001

    private let vertices: [SIMD3<Float>]
    private let faces: [UInt32]
    private let eye: SIMD3<Float>
    private let origin: CGPoint
    private let columns: Int
    private let rows: Int
    private var facesByCell: [[Int]]
    private var facesOutsideDepthRange: [Int] = []

    init?(vertices: [SIMD3<Float>], faces: [UInt32], view: SCNView, region: CGRect) {
        guard let camera = view.pointOfView, camera.camera?.usesOrthographicProjection == false else { return nil }
        self.vertices = vertices
        self.faces = faces
        eye = camera.presentation.simdWorldPosition
        origin = region.origin
        columns = Int(region.width / Self.cellSize) + 1
        rows = Int(region.height / Self.cellSize) + 1
        facesByCell = Array(repeating: [], count: columns * rows)
        let projected = vertices.map { view.projectPoint(SCNVector3($0)) }
        for face in 0..<(faces.count / 3) {
            let corners = (0..<3).map { projected[Int(faces[face * 3 + $0])] }
            guard corners.allSatisfy({ $0.z >= 0 && $0.z <= 1 }) else { facesOutsideDepthRange.append(face); continue }
            let x = corners.map { ($0.x - origin.x) / Self.cellSize }, y = corners.map { ($0.y - origin.y) / Self.cellSize }
            let margin = 0.5 / Self.cellSize
            let left = Int(floor(x.min()! - margin)), right = Int(floor(x.max()! + margin))
            let bottom = Int(floor(y.min()! - margin)), top = Int(floor(y.max()! + margin))
            guard right >= 0, top >= 0, left < columns, bottom < rows else { continue }
            for row in max(bottom, 0)...min(top, rows - 1) {
                for column in max(left, 0)...min(right, columns - 1) { facesByCell[row * columns + column].append(face) }
            }
        }
    }

    func visibility(of face: Int, centroid: SIMD3<Float>, at point: CGPoint) -> Visibility {
        let direction = centroid - eye
        let column = Int((point.x - origin.x) / Self.cellSize), row = Int((point.y - origin.y) / Self.cellSize)
        var result = isThin(face, along: direction) ? Visibility.uncertain : .visible
        for other in facesByCell[row * columns + column] where other != face {
            switch occlusion(by: other, along: direction) {
            case .hidden: return .hidden
            case .uncertain: result = .uncertain
            case .visible: break
            }
        }
        if facesOutsideDepthRange.contains(where: { $0 != face && occlusion(by: $0, along: direction) != .visible }) { return .uncertain }
        return result
    }

    private func isThin(_ face: Int, along direction: SIMD3<Float>) -> Bool {
        let corner = vertices[Int(faces[face * 3])]
        let first = vertices[Int(faces[face * 3 + 1])] - corner, second = vertices[Int(faces[face * 3 + 2])] - corner
        let determinant = simd_dot(first, simd_cross(direction, second))
        return determinant * determinant <= Self.thinTriangleLimit * simd_length_squared(first) * simd_length_squared(second) * simd_length_squared(direction)
    }

    private func occlusion(by face: Int, along direction: SIMD3<Float>) -> Visibility {
        let corner = vertices[Int(faces[face * 3])]
        let first = vertices[Int(faces[face * 3 + 1])] - corner, second = vertices[Int(faces[face * 3 + 2])] - corner
        let normal = simd_cross(direction, second), determinant = simd_dot(first, normal)
        guard determinant != 0 else { return .visible }
        let offset = eye - corner, u = simd_dot(offset, normal) / determinant
        guard u >= -Self.edgeTolerance, u <= 1 + Self.edgeTolerance else { return .visible }
        let cross = simd_cross(offset, first), v = simd_dot(direction, cross) / determinant
        guard v >= -Self.edgeTolerance, u + v <= 1 + Self.edgeTolerance else { return .visible }
        let depth = simd_dot(second, cross) / determinant
        guard depth > 0, depth < 1 + Self.depthTolerance else { return .visible }
        let nearEdge = min(u, v) < Self.edgeTolerance || u + v > 1 - Self.edgeTolerance
        return isThin(face, along: direction) || nearEdge || depth > 1 - Self.depthTolerance ? .uncertain : .hidden
    }
}
