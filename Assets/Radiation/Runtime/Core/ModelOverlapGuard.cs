using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>
    /// Не даёт модели оказаться внутри другой модели при перемещении и размещении.
    ///
    /// Одной проверки <see cref="Physics.ComputePenetration"/> недостаточно:
    /// «Арматура», «Зеркало», «Излучатель» и «Магнит» используют невыпуклые
    /// MeshCollider, а ComputePenetration такие формы не поддерживает и молча
    /// сообщает «пересечения нет» — именно поэтому объект проезжал сквозь них.
    /// Поэтому для каждой пары коллайдеров сначала идёт точная проверка
    /// ComputePenetration (если обе формы выпуклые), а иначе — пересечение
    /// мировых габаритов (Bounds), которое работает и для невыпуклых мешей.
    ///
    /// Допуск контакта задаётся как доля меньшего габарита коллайдеров, чтобы
    /// касание поверхности не считалось перекрытием, а маленькие модели
    /// (зеркало — 0.02) не «проходили» друг сквозь друга.
    /// </summary>
    public static class ModelOverlapGuard
    {
        /// <summary>Допустимое взаимное проникновение как доля меньшего габарита коллайдера.</summary>
        public const float ContactTolerance = 0.02f;

        /// <summary>
        /// Сколько отрезков дробится путь за один кадр. Курсор может уехать за
        /// кадр дальше толщины препятствия, и без дробления модель «проскочила»
        /// бы сквозь него.
        /// </summary>
        private const int MaxSubSteps = 64;

        private static readonly List<Collider> ownColliders = new();
        private static readonly List<Bounds> ownBounds = new();
        private static readonly List<Collider> blockers = new();
        private static readonly List<Bounds> blockerBounds = new();

        /// <summary>Глубина проникновения модели в другие модели в текущем положении (0 — не перекрывается).</summary>
        public static float PenetrationDepth(GameObject candidate)
        {
            if (!Prepare(candidate)) return 0f;
            CollectBlockers(candidate, Vector3.zero);
            return DepthAt(Vector3.zero);
        }

        /// <summary>Перекрывается ли модель с другой моделью сцены.</summary>
        public static bool Overlaps(GameObject candidate) => PenetrationDepth(candidate) > 0f;

        /// <summary>Перемещение со скольжением вдоль препятствия.</summary>
        public static bool TryMove(GameObject target, Vector3 desiredPosition, out Vector3 appliedPosition) =>
            TryMove(target, desiredPosition, true, out appliedPosition);

        /// <summary>
        /// Перемещает модель в <paramref name="desiredPosition"/>, но не внутрь
        /// другой модели. Если путь перекрыт, модель останавливается у
        /// препятствия, а при <paramref name="allowSlide"/> дополнительно
        /// пробует свободную ось — иначе перетаскивание «замирало» бы на каждом
        /// касании.
        ///
        /// Возвращает true, если модель сдвинулась (пусть и не до конца пути).
        /// <paramref name="appliedPosition"/> — фактическая позиция модели.
        /// </summary>
        public static bool TryMove(GameObject target, Vector3 desiredPosition, bool allowSlide, out Vector3 appliedPosition)
        {
            appliedPosition = Vector3.zero;
            if (target == null) return false;
            Transform transform = target.transform;
            Vector3 origin = transform.position;
            appliedPosition = origin;

            // Модель без собственных коллайдеров (например, только дочерняя
            // ручка выбора) не может пересечься ни с чем — двигаем как просили.
            if (!Prepare(target))
            {
                transform.position = desiredPosition;
                appliedPosition = desiredPosition;
                return true;
            }

            CollectBlockers(target, desiredPosition - origin);
            // Уже перекрытую модель (вдвинули масштабом, поворотом или она попала
            // внутрь до запуска) нельзя запирать навсегда: разрешаем двигаться,
            // но не глубже текущего проникновения, иначе из перекрытия не выйти.
            float budget = DepthAt(Vector3.zero);

            Vector3 reached = Advance(origin, desiredPosition, budget);
            if (Moved(reached, origin)) return Commit(transform, reached, ref appliedPosition);
            if (!allowSlide) return false;

            // Скольжение вдоль препятствия: одна ось часто остаётся свободной.
            reached = Advance(origin, new Vector3(desiredPosition.x, desiredPosition.y, origin.z), budget);
            if (Moved(reached, origin)) return Commit(transform, reached, ref appliedPosition);
            reached = Advance(origin, new Vector3(origin.x, desiredPosition.y, desiredPosition.z), budget);
            if (Moved(reached, origin)) return Commit(transform, reached, ref appliedPosition);
            return false;
        }

        /// <summary>
        /// Датчик, созданный полем дозиметров. Такие коллайдеры — часть
        /// измерительной сетки, а не модель сцены: они не должны запрещать ни
        /// размещение, ни перемещение.
        /// </summary>
        public static bool IsDosimeterFieldSensor(Transform target)
        {
            bool sensor = false;
            for (Transform node = target; node != null; node = node.parent)
            {
                if (!sensor && node.GetComponent<RadiationDosimeter>() != null) sensor = true;
                if (node.GetComponent<RadiationDosimeterField>() != null) return sensor;
            }
            return false;
        }

        /// <summary>Синхронизирует физику и собирает собственные коллайдеры модели вместе с их габаритами.</summary>
        private static bool Prepare(GameObject candidate)
        {
            ownColliders.Clear();
            ownBounds.Clear();
            if (candidate == null) return false;
            // Габариты коллайдера считаются по физической сцене, поэтому после
            // изменения Transform её нужно синхронизировать.
            Physics.SyncTransforms();
            foreach (Collider collider in candidate.GetComponentsInChildren<Collider>(true))
            {
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                ownColliders.Add(collider);
                ownBounds.Add(collider.bounds);
            }
            return ownBounds.Count > 0;
        }

        /// <summary>Собирает коллайдеры других моделей, которые могут встретиться на пути.</summary>
        private static void CollectBlockers(GameObject candidate, Vector3 offset)
        {
            blockers.Clear();
            blockerBounds.Clear();
            for (int i = 0; i < ownBounds.Count; i++)
            {
                // Габарит с запасом на весь путь: дальше проверяются отдельные
                // положения модели, новых коллайдеров на пути уже не появится.
                Bounds swept = Sweep(ownBounds[i], offset);
                Collider[] hits = Physics.OverlapBox(swept.center, swept.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
                for (int h = 0; h < hits.Length; h++)
                {
                    Collider hit = hits[h];
                    if (!IsBlockingModel(hit, candidate) || blockers.Contains(hit)) continue;
                    blockers.Add(hit);
                    blockerBounds.Add(hit.bounds);
                }
            }
        }

        /// <summary>
        /// Коллайдер чужой модели, внутрь которой заходить нельзя. Пол и стены
        /// сцены не считаются: модели на них стоят, и касание поверхности не
        /// должно отменять размещение.
        /// </summary>
        private static bool IsBlockingModel(Collider hit, GameObject candidate)
        {
            if (hit == null || !hit.enabled || hit.isTrigger) return false;
            Transform hitTransform = hit.transform;
            if (hitTransform.IsChildOf(candidate.transform) || candidate.transform.IsChildOf(hitTransform)) return false;
            if (hit.GetComponentInParent<RadiationInteractionHandle>() != null) return false;
            if (hit.GetComponentInParent<RadiationParticle>() != null) return false;
            if (IsDosimeterFieldSensor(hitTransform)) return false;
            // Проверяем все реальные коллайдеры, а не только объекты с
            // IInspectable. Иначе обычный BoxCollider/MeshCollider без UI-компонента
            // оставался проницаемым и модель могла оказаться внутри него.
            // Пол и стены тоже попадают сюда: контакт с ними не считается
            // перекрытием, но проникновение под поверхность будет заблокировано.
            return true;
        }

        /// <summary>Максимальное проникновение в чужую модель при сдвиге модели на <paramref name="offset"/>.</summary>
        private static float DepthAt(Vector3 offset)
        {
            float deepest = 0f;
            for (int i = 0; i < ownColliders.Count; i++)
            {
                Bounds own = Shift(ownBounds[i], offset);
                for (int j = 0; j < blockerBounds.Count; j++)
                {
                    float depth = Penetration(ownColliders[i], own, offset, blockers[j], blockerBounds[j]);
                    if (depth > deepest) deepest = depth;
                }
            }
            return deepest;
        }

        private static float Penetration(Collider own, Bounds ownBounds, Vector3 offset, Collider other, Bounds otherBounds)
        {
            // Касание поверхности — ещё не перекрытие, поэтому допуск привязан
            // к меньшему габариту пары: у большой стены он в сантиметрах, у
            // маленькой модели — в её собственных единицах.
            float tolerance = ContactTolerance * Mathf.Min(SmallestExtent(ownBounds), SmallestExtent(otherBounds));
            if (!SupportsPenetration(own) || !SupportsPenetration(other))
                return BoundsPenetration(ownBounds, otherBounds, tolerance);

            // Перетаскивание не вращает модель, поэтому для проверки другого
            // положения достаточно сдвинуть её центр; поворот остаётся прежним.
            Vector3 ownPosition = own.transform.position + offset;
            if (Physics.ComputePenetration(own, ownPosition, own.transform.rotation,
                    other, other.transform.position, other.transform.rotation, out _, out float distance))
                return distance > tolerance ? distance : 0f;
            return 0f;
        }

        /// <summary>ComputePenetration поддерживает только выпуклые формы.</summary>
        private static bool SupportsPenetration(Collider collider) => collider is not MeshCollider mesh || mesh.convex;

        /// <summary>Проникновение по габаритам — единственная проверка для невыпуклых мешей.</summary>
        private static float BoundsPenetration(Bounds own, Bounds other, float tolerance)
        {
            Vector3 overlap = Vector3.Min(own.max, other.max) - Vector3.Max(own.min, other.min);
            float depth = Mathf.Min(overlap.x, Mathf.Min(overlap.y, overlap.z));
            return depth > tolerance ? depth : 0f;
        }

        /// <summary>
        /// Ведёт модель по отрезку, останавливаясь на последнем свободном
        /// положении. Дробление пути не даёт проскочить сквозь препятствие,
        /// если курсор за кадр ушёл дальше его толщины.
        /// </summary>
        private static Vector3 Advance(Vector3 origin, Vector3 destination, float budget)
        {
            Vector3 delta = destination - origin;
            float distance = delta.magnitude;
            if (distance <= 0.000001f) return destination;
            float step = Mathf.Max(0.0001f, 0.5f * SmallestOwnExtent());
            int steps = Mathf.Clamp(Mathf.CeilToInt(distance / step), 1, MaxSubSteps);
            Vector3 reached = origin;
            for (int i = 1; i <= steps; i++)
            {
                Vector3 position = origin + delta * ((float)i / steps);
                if (DepthAt(position - origin) > budget) break;
                reached = position;
            }
            return reached;
        }

        private static bool Commit(Transform transform, Vector3 position, ref Vector3 appliedPosition)
        {
            transform.position = position;
            appliedPosition = position;
            // Дальше по кадру модель выбирают и проверяют лучом — физика должна
            // знать новое положение, иначе клик попадёт по старому месту.
            Physics.SyncTransforms();
            return true;
        }

        private static bool Moved(Vector3 reached, Vector3 origin) => (reached - origin).sqrMagnitude > 1e-10f;

        private static Bounds Shift(Bounds bounds, Vector3 offset)
        {
            bounds.center += offset;
            return bounds;
        }

        /// <summary>Габарит, накрывающий оба положения модели: исходное и сдвинутое на <paramref name="offset"/>.</summary>
        private static Bounds Sweep(Bounds bounds, Vector3 offset)
        {
            Bounds swept = bounds;
            swept.center += offset * 0.5f;
            swept.extents += new Vector3(Mathf.Abs(offset.x), Mathf.Abs(offset.y), Mathf.Abs(offset.z)) * 0.5f;
            return swept;
        }

        private static float SmallestExtent(Bounds bounds)
        {
            Vector3 size = bounds.size;
            return Mathf.Min(size.x, Mathf.Min(size.y, size.z));
        }

        /// <summary>Наименьший габарит среди собственных коллайдеров модели.</summary>
        private static float SmallestOwnExtent()
        {
            float smallest = float.PositiveInfinity;
            foreach (Bounds bounds in ownBounds)
                smallest = Mathf.Min(smallest, SmallestExtent(bounds));
            return float.IsPositiveInfinity(smallest) ? 0f : smallest;
        }
    }
}